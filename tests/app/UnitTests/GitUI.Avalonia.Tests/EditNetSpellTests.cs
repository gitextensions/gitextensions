using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtUtils.GitUI.Theming;
using GitUI.AutoCompletion;
using GitUI.CommandsDialogs;
using GitUI.SpellChecker;
using NetSpell.SpellChecker.Dictionary;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class EditNetSpellTests
{
    private string _originalApplicationExecutablePath = null!;
    private string _originalDictionary = null!;
    private bool _originalMarkIllFormedLines;
    private bool _originalProvideAutocompletion;

    [SetUp]
    public void SetUp()
    {
        GitUI.ThreadHelper.JoinableTaskContext = new Microsoft.VisualStudio.Threading.JoinableTaskContext();
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        _originalApplicationExecutablePath = settingsAccessor.ApplicationExecutablePath;
        settingsAccessor.ApplicationExecutablePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GitExtensions.Avalonia.exe");
        _originalDictionary = AppSettings.Dictionary;
        _originalMarkIllFormedLines = AppSettings.MarkIllFormedLinesInCommitMsg;
        _originalProvideAutocompletion = AppSettings.ProvideAutocompletion;
        AppSettings.Dictionary = "en-US";
        AppSettings.MarkIllFormedLinesInCommitMsg.Value = true;
        AppSettings.ProvideAutocompletion.Value = true;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.GetTestAccessor().ApplicationExecutablePath = _originalApplicationExecutablePath;
        AppSettings.Dictionary = _originalDictionary;
        AppSettings.MarkIllFormedLinesInCommitMsg.Value = _originalMarkIllFormedLines;
        AppSettings.ProvideAutocompletion.Value = _originalProvideAutocompletion;
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [NonParallelizable]
    public void EditNetSpell_should_use_bundled_dictionaries_when_the_windows_installation_has_none()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.Dictionary = "en-US";
        AppSettings.GetTestAccessor().ApplicationExecutablePath = Path.Combine(Path.GetDirectoryName(settings.WindowPositionPath)!, "GitExtensions.exe");
        Directory.Exists(AppSettings.GetDictionaryDir()).Should().BeFalse();

        EditNetSpell control = new() { Text = "This sentnce has an error." };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        Window window = new() { Content = control };
        try
        {
            window.Show();
            control.CheckSpelling();
            accessor.DictionaryPath.Should().Be(Path.Combine(AppContext.BaseDirectory, "Dictionaries"));
            accessor.MisspelledWords.Select(range => control.Text[range.Start..range.End]).Should().Contain("sentnce");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public void EditNetSpell_should_load_a_dictionary_with_an_extensionless_apphost(bool installedDictionaryExists)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The extensionless apphost is used on Unix.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.Dictionary = "en-US";
        string deployedDictionaries = Path.Combine(AppContext.BaseDirectory, "Dictionaries");
        string installDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.EditNetSpellAppHost-{Guid.NewGuid():N}");
        string installedDictionaries = Path.Combine(installDirectory, "Dictionaries");
        const string failFast = "GITEXTENSIONS_DEBUG_FAIL_FAST";
        string? previousFailFast = Environment.GetEnvironmentVariable(failFast);
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string previousExecutablePath = settingsAccessor.ApplicationExecutablePath;
        try
        {
            if (installedDictionaryExists)
            {
                Directory.CreateDirectory(installedDictionaries);
                foreach (string source in Directory.GetFiles(deployedDictionaries, "en-US.*"))
                {
                    File.Copy(source, Path.Combine(installedDictionaries, Path.GetFileName(source)));
                }
            }

            AppSettings.SetInstallDir(installDirectory);
            settingsAccessor.ApplicationExecutablePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GitExtensions.Avalonia");
            Environment.SetEnvironmentVariable(failFast, "1");
            EditNetSpell control = new() { Text = "This sentnce has an error." };
            EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
            Window window = new() { Content = control };
            try
            {
                window.Show();
                control.CheckSpelling();
                accessor.DictionaryPath.Should().Be(installedDictionaryExists ? installedDictionaries : deployedDictionaries);
                accessor.MisspelledWords.Select(range => control.Text[range.Start..range.End]).Should().Contain("sentnce");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(failFast, previousFailFast);
            settingsAccessor.ApplicationExecutablePath = previousExecutablePath;
            TestDirectory.Delete(installDirectory);
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_use_the_deployed_dictionary_and_offer_corrections()
    {
        EditNetSpell control = new();
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        Window window = new() { Content = control };
        window.Show();
        control.Text = "This sentnce contains a misspeling.";

        try
        {
            control.CheckSpelling();

            File.Exists(Path.Combine(accessor.DictionaryPath, "en-US.dic")).Should().BeTrue();
            accessor.MisspelledWords.Select(range => control.Text[range.Start..range.End])
                .Should().Contain(["sentnce", "misspeling"]);

            control.CaretIndex = control.Text.IndexOf("sentnce", StringComparison.Ordinal) + 2;
            accessor.OpenContextMenu();

            accessor.ContextMenu.Items.OfType<MenuItem>().Select(item => item.Header?.ToString())
                .Should().Contain(["sentence", "Add to dictionary", "Dictionary"]);
            accessor.ContextMenu.Items.OfType<MenuItem>()
                .Where(item => item.Header?.ToString() is "Cut" or "Copy" or "Paste" or "Delete")
                .Should().OnlyContain(item => item.IsEnabled);

            MenuItem correction = accessor.ContextMenu.Items.OfType<MenuItem>()
                .Single(item => item.Header?.ToString() == "sentence");
            correction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            control.Text.Should().StartWith("This sentence contains");
            control.SelectionStart.Should().BeLessThanOrEqualTo(control.Text.Length);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_execute_the_original_dictionary_and_marking_menu_actions()
    {
        EditNetSpell control = new() { Text = "subject\n\nbody" };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        accessor.OpenContextMenu();

        MenuItem dictionary = accessor.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => item.Header?.ToString() == "Dictionary");
        MenuItem none = dictionary.Items.OfType<MenuItem>()
            .Single(item => item.Header?.ToString() == "None");
        none.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.Dictionary.Should().Be("None");

        MenuItem marking = accessor.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => item.Header?.ToString() == "Mark ill formed lines");
        bool previousMarking = AppSettings.MarkIllFormedLinesInCommitMsg;
        marking.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        AppSettings.MarkIllFormedLinesInCommitMsg.Value.Should().Be(!previousMarking);
    }

    [AvaloniaTest]
    public async Task EditNetSpell_should_execute_the_original_ignore_remove_and_edit_menu_actions()
    {
        WinFormsShims.IClipboard? originalClipboard;
        try
        {
            originalClipboard = WinFormsShims.ShimHost.Clipboard;
        }
        catch (InvalidOperationException)
        {
            originalClipboard = null;
        }

        RecordingClipboard clipboard = new();
        WinFormsShims.ShimHost.Clipboard = clipboard;
        EditNetSpell control = new();
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        Window window = new() { Content = control };
        window.Show();

        try
        {
            control.Text = "sentnce";
            control.CheckSpelling();
            control.CaretIndex = 2;
            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Ignore word");
            control.Text.Should().Be("sentnce");
            accessor.MisspelledWords.Should().ContainSingle(
                "the source Ignore action skips only the current NetSpell pass and then starts a fresh check");

            control.Text = "misspeling";
            control.CheckSpelling();
            control.CaretIndex = 2;
            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Remove word");
            control.Text.Should().BeEmpty();

            control.Text = "alpha beta";
            control.SelectionStart = 0;
            control.SelectionLength = 5;
            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Copy");
            (await window.Clipboard!.TryGetTextAsync()).Should().Be("alpha");
            control.Text.Should().Be("alpha beta");

            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Cut");
            control.Text.Should().Be(" beta");
            (await window.Clipboard!.TryGetTextAsync()).Should().Be("alpha");

            control.SelectionStart = 0;
            control.SelectionLength = 1;
            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Delete");
            control.Text.Should().Be("beta");

            control.SelectionStart = control.Text.Length;
            control.SelectionLength = 0;
            clipboard.SetText("alpha");
            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Paste");
            control.Text.Should().Be("betaalpha");

            accessor.OpenContextMenu();
            ClickMenuItem(accessor, "Select all");
            control.SelectedText.Should().Be("betaalpha");

            control.IsEnabled = false;
            accessor.TextBox.IsReadOnly.Should().BeTrue();
            control.IsEnabled = true;
            accessor.TextBox.IsReadOnly.Should().BeFalse();
        }
        finally
        {
            WinFormsShims.ShimHost.Clipboard = originalClipboard!;
            window.Close();
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_add_a_word_only_to_an_isolated_dictionary_copy()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.Dictionary = "en-US";
        string originalDictionaryDirectory = Path.Combine(AppContext.BaseDirectory, "Dictionaries");
        string temporaryRoot = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.EditNetSpellDictionary-{Guid.NewGuid():N}");
        string temporaryDictionaryDirectory = Path.Combine(temporaryRoot, "Dictionaries");
        Directory.CreateDirectory(temporaryDictionaryDirectory);
        foreach (string source in Directory.GetFiles(originalDictionaryDirectory, "en-US.*"))
        {
            File.Copy(source, Path.Combine(temporaryDictionaryDirectory, Path.GetFileName(source)));
        }

        if (!OperatingSystem.IsWindows())
        {
            AppSettings.SetInstallDir(temporaryRoot);
        }

        AppSettings.GetTestAccessor().ApplicationExecutablePath = Path.Combine(temporaryRoot, "GitExtensions.Avalonia.exe");
        EditNetSpell control = new() { Text = "paritification" };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        Window window = new() { Content = control };
        window.Show();
        WordDictionary? dictionary = null;
        string? originalUserFile = null;

        try
        {
            control.CheckSpelling();
            accessor.DictionaryPath.Should().Be(temporaryDictionaryDirectory);
            accessor.MisspelledWords.Should().ContainSingle();
            control.CaretIndex = 2;
            accessor.OpenContextMenu();

            dictionary = (WordDictionary)typeof(EditNetSpell)
                .GetField("_wordDictionary", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null)!;
            originalUserFile = dictionary.UserFile;
            string userDictionary = Path.Combine(temporaryRoot, "user.dic");
            dictionary.UserFile = userDictionary;
            ClickMenuItem(accessor, "Add to dictionary");

            accessor.MisspelledWords.Should().BeEmpty();
            File.ReadAllLines(userDictionary).Should().Contain("paritification");
            Path.GetFullPath(userDictionary).Should().StartWith(Path.GetFullPath(temporaryRoot));
        }
        finally
        {
            if (dictionary is not null)
            {
                dictionary.UserFile = originalUserFile!;
            }

            window.Close();
            AppSettings.GetTestAccessor().ApplicationExecutablePath = _originalApplicationExecutablePath;
            TestDirectory.Delete(temporaryRoot);
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_delete_one_punctuation_run_on_CtrlBackspace()
    {
        EditNetSpell control = new() { Text = "src./" };
        using InitializedTestForm window = new() { Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        TextBox editor = control.GetSpellTestAccessor().TextBox;
        editor.Focus().Should().BeTrue();
        editor.CaretIndex = 5;
        editor.ClearSelection();
        window.PressKey(Key.Back, PhysicalKey.Backspace, RawInputModifiers.Control);
        control.Text.Should().Be("src.");
        editor.CaretIndex.Should().Be(4);
    }

    [AvaloniaTest]
    public void EditNetSpell_should_match_the_original_read_only_background_in_light_and_dark_themes()
    {
        EditNetSpell control = new();
        Window window = new()
        {
            Content = control,
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
        };
        window.Show();
        TextBox textBox = control.GetSpellTestAccessor().TextBox;
        textBox.IsReadOnly = true;
        Dispatcher.UIThread.RunJobs();

        textBox.Background.Should().BeOfType<SolidColorBrush>()
            .Which.Color.Should().Be(Color.FromRgb(240, 240, 240));

        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Dispatcher.UIThread.RunJobs();
        textBox.Background.Should().BeOfType<SolidColorBrush>()
            .Which.Color.Should().Be(Color.FromRgb(46, 46, 46));
        window.Close();
    }

    [AvaloniaTest]
    public void EditNetSpell_should_use_the_native_placeholder_for_the_original_watermark_contract()
    {
        EditNetSpell control = new();

        control.WatermarkText = "Commit message";

        control.GetSpellTestAccessor().TextBox.PlaceholderText.Should().Be("Commit message");
        control.Text.Should().BeEmpty();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void EditNetSpell_should_paint_the_watermark_only_in_an_empty_unfocused_editor(bool dark)
    {
        EditNetSpell control = new() { WatermarkText = "Enter commit message" };
        Button other = new() { Content = "Other" };
        Window window = new()
        {
            Content = new StackPanel { Children = { other, control } },
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        try
        {
            window.Show();
            other.Focus().Should().BeTrue();
            window.UpdateLayout();
            TextBox box = control.GetSpellTestAccessor().TextBox;
            TextBlock hint = box.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "PART_Placeholder");
            hint.IsEffectivelyVisible.Should().BeTrue();
            hint.FontStyle.Should().Be(FontStyle.Italic);
            hint.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#969696" : "#6D6D6D"));
            hint.Opacity.Should().Be(1);

            box.Focus().Should().BeTrue();
            window.UpdateLayout();
            box.IsFocused.Should().BeTrue();
            hint.Text.Should().BeNullOrEmpty();
            control.Text.Should().BeEmpty();
            control.Text = "Summary";
            other.Focus().Should().BeTrue();
            window.UpdateLayout();
            hint.IsEffectivelyVisible.Should().BeFalse();
            control.Text = string.Empty;
            window.UpdateLayout();
            hint.IsEffectivelyVisible.Should().BeTrue();
            hint.Text.Should().Be("Enter commit message");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_preserve_the_original_editor_boundary_and_line_marks()
    {
        AppSettings.Dictionary = "None";
        EditNetSpell control = new();
        int textAssigned = 0;
        control.TextAssigned += (_, _) => textAssigned++;
        control.Text = new string('a', 51) + "\n\nbody";
        control.CaretIndex = 53;

        control.CheckSpelling();

        textAssigned.Should().Be(1);
        control.LineCount().Should().Be(3);
        control.LineLength(0).Should().Be(51);
        control.CurrentLine.Should().Be(3);
        control.CurrentColumn.Should().Be(1);
        control.GetSpellTestAccessor().IllFormedLines.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new TextPos(50, 51));

        control.Text = "abcdef";
        control.SelectionStart = 1;
        control.SelectionLength = 3;
        control.SelectionStart = 2;
        control.SelectionLength.Should().Be(3);
        control.SelectedText.Should().Be("cde");

        control.SelectionStart = 4;
        control.SelectionLength = 0;
        control.ReplaceLine(0, "uvwxyz");
        control.CaretIndex.Should().Be(4);
        control.Text.Should().Be("uvwxyz");
        control.Text = "\nbody";
        control.CaretIndex = 0;
        control.CurrentColumn.Should().Be(1);

        control.Text = "subject\n\nbody";
        control.ChangeTextColor(2, 0, 4, System.Drawing.Color.Red);
        control.GetSpellTestAccessor().ForegroundRanges.Should().ContainSingle()
            .Which.Should().Be(new SpellCheckAdorner.TextColorRange(new TextPos(9, 13), Colors.Red));

        control.EnsureEmptyLine(addBullet: true, afterLine: 2);
        control.Text.Should().Be($"subject\n\n{Environment.NewLine} - body");
    }

    [AvaloniaTest]
    public void EditNetSpell_should_allow_its_owner_to_extend_the_context_menu()
    {
        EditNetSpell control = new();
        MenuItem ownerItem = new() { Header = "Owner action" };
        control.ContextMenuPopulating += (_, menu) => ((IList<object>)menu.ItemsSource!).Insert(0, ownerItem);

        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        accessor.OpenContextMenu();

        accessor.ContextMenu.Items.OfType<object>().First().Should().BeSameAs(ownerItem);
    }

    [AvaloniaTest]
    public void EditNetSpell_should_notify_the_open_popup_when_rebuilding_its_context_menu()
    {
        EditNetSpell control = new() { Text = "sentnce" };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        System.Collections.Specialized.INotifyCollectionChanged items = accessor.ContextMenu.ItemsSource.Should()
            .BeAssignableTo<System.Collections.Specialized.INotifyCollectionChanged>().Subject;
        int notificationCount = 0;
        items.CollectionChanged += (_, _) => notificationCount++;

        accessor.OpenContextMenu();

        notificationCount.Should().BeGreaterThan(0);
        accessor.ContextMenu.Items.Should().NotBeEmpty();
    }

    [AvaloniaTest]
    public void EditNetSpell_should_materialize_the_rebuilt_context_menu_in_its_popup()
    {
        EditNetSpell control = new() { Text = "sentnce" };
        MenuItem ownerItem = new() { Header = "Word wrap" };
        control.ContextMenuPopulating += (_, menu) => ((IList<object>)menu.ItemsSource!).Insert(0, ownerItem);
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        Window window = new() { Content = control };
        window.Show();
        accessor.TextBox.Focus();

        accessor.TextBox.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
        accessor.ContextMenu.Open(accessor.TextBox);
        Dispatcher.UIThread.RunJobs();

        accessor.ContextMenu.IsOpen.Should().BeTrue();
        Control overlayHost = window.GetVisualDescendants().OfType<Control>()
            .Single(control => control.GetType().Name == "OverlayPopupHost");
        overlayHost.Bounds.Width.Should().BeGreaterThan(2);
        MenuItem[] rows = [.. accessor.ContextMenu.Items.OfType<MenuItem>()];
        rows.Should().Contain(ownerItem);
        rows.Length.Should().BeGreaterThan(1);
        rows.Should().OnlyContain(item => item.Bounds.Height > 0 && item.Bounds.Height == ownerItem.Bounds.Height);
        GitUI.Compat.WinFormsToolStripMenuSizer.ApplyContextMenu(accessor.ContextMenu, 1.5);
        Dispatcher.UIThread.RunJobs();
        rows.Should().OnlyContain(item => item.Height == ownerItem.Height && item.MinWidth == ownerItem.MinWidth);
        overlayHost.GetVisualDescendants().OfType<MenuItem>().Should().NotBeEmpty();
        accessor.ContextMenu.Close();
        window.Close();
    }

    [AvaloniaTest]
    public void Capture_driver_should_open_the_spelling_menu_at_the_same_misspelled_word_as_WinForms()
    {
        EditNetSpell control = new() { Text = "sentnce Br" };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        control.CaretIndex = control.Text.Length;
        int originalCaretIndex = control.CaretIndex;
        Window window = new() { Width = 386, Height = 336, Content = control };
        window.Show();

        try
        {
            using (AvaloniaControlStateDriver.Apply(
                       control,
                       new CaptureStatePlan
                       {
                           Id = "spelling.open",
                           Kind = CaptureStateKind.MenuOpen,
                           TargetField = "SpellCheckContextMenu",
                       }))
            {
                control.CaretIndex.Should().Be(2);
                window.Bounds.Height.Should().BeGreaterThanOrEqualTo(900);
                Control popupHost = window.GetVisualDescendants().OfType<Control>()
                    .Single(candidate => candidate.GetType().Name == "OverlayPopupHost");
                if (OperatingSystem.IsWindows())
                {
                    popupHost.Bounds.Width.Should().Be(206);
                }
                else
                {
                    popupHost.Bounds.Width.Should().BeGreaterThan(2);
                }

                popupHost.Bounds.Height.Should().Be(374);
                CaptureNode textBox = new AvaloniaControlTreeReader(control, renderScale: 1)
                    .ReadPrimary(control, new Avalonia.PixelSize(386, 336))
                    .Root.Children.Single(child => child.FieldName == "TextBox");
                textBox.Focused.Should().BeTrue();
                accessor.ContextMenu.Items.OfType<MenuItem>()
                    .Select(item => item.Header?.ToString())
                    .Should().Contain("sentence");
            }

            control.CaretIndex.Should().Be(originalCaretIndex);
        }
        finally
        {
            accessor.ContextMenu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Capture_tree_should_project_the_source_editor_and_integral_autocomplete_list()
    {
        EditNetSpell control = new() { Text = "Br" };
        EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
        control.CaretIndex = control.Text.Length;
        Window window = new() { Width = 386, Height = 336, Content = control };
        window.Show();

        try
        {
            accessor.ShowAutoCompleteForCapture(
            [
                new AutoCompleteWord("BranchParser"),
                new AutoCompleteWord("BranchPolicy"),
            ]);
            Dispatcher.UIThread.RunJobs();

            CaptureNode root = new AvaloniaControlTreeReader(control, renderScale: 1)
                .ReadPrimary(control, new Avalonia.PixelSize(386, 336))
                .Root;
            root.BorderStyle.Should().Be("None");
            root.Anchor.Should().Equal("Top", "Left");
            root.Dock.Should().Be("None");
            root.AutoSize.Should().BeFalse();
            root.Alignment.Should().BeNull();
            root.Children.Select(child => child.FieldName).Should().Equal("TextBox", "AutoComplete");

            CaptureNode autoComplete = root.Children.Single(child => child.FieldName == "AutoComplete");
            autoComplete.BoundsDip.Should().Be(new CaptureRectangleF { X = 16, Y = 15.4339m, Width = 80, Height = 32 });
            autoComplete.ClientSizeDip.Should().Be(new CaptureSizeF { Width = 78, Height = 30 });

            autoComplete.Text.Should().Be("BranchParser");
            autoComplete.Selected.Should().BeTrue();
        }
        finally
        {
            accessor.CloseAutoComplete();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_host_the_same_name_spell_check_editor()
    {
        FormCommit form = new();

        form.GetTestAccessor().Message.Should().BeOfType<EditNetSpell>();
    }

    [AvaloniaTest]
    public void EditNetSpell_should_retain_the_original_translation_keys()
    {
        EditNetSpell control = new();
        control.Text = "User-authored commit message";
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);
        control.TranslateItems(translation);

        (string Field, string Text)[] expected =
        [
            ("_addToDictionaryText", "Add to dictionary"),
            ("_autoCompletionText", "Provide auto completion"),
            ("_copyMenuItemText", "Copy"),
            ("_cutMenuItemText", "Cut"),
            ("_deleteMenuItemText", "Delete"),
            ("_dictionaryText", "Dictionary"),
            ("_ignoreWordText", "Ignore word"),
            ("_markIllFormedLinesText", "Mark ill formed lines"),
            ("_pasteMenuItemText", "Paste"),
            ("_removeWordText", "Remove word"),
            ("_selectAllMenuItemText", "Select all"),
        ];
        foreach ((string field, string text) in expected)
        {
            translation.Received(1).AddTranslationItem(nameof(EditNetSpell), field, "Text", text);
        }

        translation.DidNotReceive().AddTranslationItem(nameof(EditNetSpell), "TextBox", "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    public async Task EditNetSpell_should_render_spell_check_marks_after_the_typing_delay()
    {
        EditNetSpell control = new()
        {
            Text = "This sentnce contains a misspeling.",
        };
        Window window = new()
        {
            Width = 400,
            Height = 200,
            Content = control,
        };

        try
        {
            window.Show();
            await Task.Delay(300);
            Dispatcher.UIThread.RunJobs();
            control.CheckSpelling();
            control.ChangeTextColor(0, 0, 4, System.Drawing.Color.Red);
            control.GetSpellTestAccessor().ForegroundRanges.Should().ContainSingle();
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
            accessor.ForegroundRanges.Should().ContainSingle();
            accessor.MisspelledWords.Should().NotBeEmpty();
            accessor.RenderedMisspellingCount.Should().Be(accessor.MisspelledWords.Count);
            accessor.RenderedForegroundRangeCount.Should().Be(1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void EditNetSpell_should_use_the_original_adapted_spell_check_colors()
    {
        EditNetSpell control = new();
        Window window = new()
        {
            Width = 400,
            Height = 200,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            EditNetSpellTestSupport.Accessor accessor = control.GetSpellTestAccessor();
            Color background = accessor.TextBox.Background
                .Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
            System.Drawing.Color drawingBackground = System.Drawing.Color.FromArgb(
                background.A,
                background.R,
                background.G,
                background.B);
            System.Drawing.Color expectedMark =
                System.Drawing.Color.FromArgb(120, 255, 255, 0).AdaptBackColor();
            System.Drawing.Color expectedWave =
                System.Drawing.Color.Red.AdaptForeColor(drawingBackground);

            accessor.IllFormedMarkColor.Should().Be(ToMediaColor(expectedMark));
            accessor.SpellingWaveColor.Should().Be(ToMediaColor(expectedWave));
        }
        finally
        {
            window.Close();
        }
    }

    private static Color ToMediaColor(System.Drawing.Color color)
        => Color.FromArgb(color.A, color.R, color.G, color.B);

    private static void ClickMenuItem(EditNetSpellTestSupport.Accessor accessor, string header)
    {
        MenuItem item = accessor.ContextMenu.Items.OfType<MenuItem>()
            .Single(candidate => candidate.Header?.ToString() == header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private sealed class RecordingClipboard : WinFormsShims.IClipboard
    {
        public string Text { get; private set; } = string.Empty;

        public void SetText(string value) => Text = value;

        public string GetText() => Text;

        public bool ContainsText() => Text.Length > 0;
    }
}
