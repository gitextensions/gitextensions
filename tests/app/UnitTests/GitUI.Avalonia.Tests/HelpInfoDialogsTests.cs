using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class HelpInfoDialogsTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void EnvironmentInfo_should_construct_and_show_the_environment_report()
    {
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);

        EnvironmentInfo control = new();
        control.FindControl<Button>("copyButton").Should().NotBeNull();
        control.FindControl<TextBlock>("environmentIssueInfo")!.Text.Should().Contain("Git Extensions");
    }

    [AvaloniaTest]
    public void EnvironmentInfo_should_match_native_96_dpi_runtime_geometry()
    {
        UserEnvironmentInformation.Initialise("9999999999999999999999999999999999abcdef", isDirty: true);
        EnvironmentInfo control = new();
        Window host = new()
        {
            Width = 346,
            Height = 123,
            Content = control,
            SizeToContent = SizeToContent.Manual,
        };

        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            control.Bounds.Should().Be(new Rect(0, 0, 346, 123));
            AssertBoundsRelativeTo(control.FindControl<Border>("tableLayoutPanel1")!, control, 0, 0, 346, 121);
            AssertBoundsRelativeTo(control.FindControl<TextBlock>("environmentIssueInfo")!, control, 0, 8, 313, 105);
            AssertBoundsRelativeTo(control.FindControl<Button>("copyButton")!, control, 321, 8, 25, 26);
            AssertBoundsRelativeTo(control.FindControl<Border>("lblSeparatorTop")!, control, 0, 0, 346, 2);
            AssertBoundsRelativeTo(control.FindControl<Border>("lblSeparatorBottom")!, control, 0, 121, 346, 2);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void FormCommandlineHelp_should_construct_and_list_the_commands()
    {
        FormCommandlineHelp form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCommandlineHelp), "$this", "Text", "Commandline usage");
        translation.Received(1).AddTranslationItem(nameof(FormCommandlineHelp), "label1", "Text", "Supported commandline arguments for\ngitex.cmd / gitex (located in the same folder as GitExtensions.exe):");
    }

    [AvaloniaTest]
    public void FormCommandlineHelp_should_match_native_96_dpi_client_geometry()
    {
        FormCommandlineHelp form = new();

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            form.ClientSize.Should().Be(new Size(394, 662));
            ScrollViewer scroll = form.GetVisualDescendants().OfType<ScrollViewer>().Single();
            TextBlock heading = form.FindControl<TextBlock>("label1")!;
            TextBlock commands = form.FindControl<TextBlock>("_NO_TRANSLATE_commands")!;
            heading.Bounds.Position.Should().Be(new Point(3, 0));
            commands.Bounds.Position.Should().Be(new Point(3, heading.Bounds.Bottom));
            heading.Bounds.Height.Should().BeGreaterThanOrEqualTo(heading.TextLayout.Height + heading.Padding.Top + heading.Padding.Bottom);
            commands.Bounds.Height.Should().BeGreaterThanOrEqualTo(commands.TextLayout.Height + commands.Padding.Bottom);
            commands.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed && !line.HasOverflowed);
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            scroll.Offset.Y.Should().BeGreaterThan(0);
            (scroll.Offset.Y + scroll.Viewport.Height).Should().BeGreaterThanOrEqualTo(commands.Bounds.Bottom);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormDonate_should_construct_and_emit_its_translation_keys()
    {
        FormDonate form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormDonate), "$this", "Text", "Donate");
        translation.Received(1).AddTranslationItem(nameof(FormDonate), "_donateText", "Text", Arg.Any<string>());
        FormDonate.DonationUrl.Should().Be("https://opencollective.com/gitextensions");
    }

    [AvaloniaTest]
    public void FormDonate_should_follow_the_original_auto_size_rows()
    {
        FormDonate form = new();

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            form.ClientSize.Should().Be(new Size(508, 237));
            Grid table = form.FindControl<Grid>("tableLayoutPanel")!;
            table.Bounds.Should().Be(new Rect(0, 0, 476, 205));
            table.TranslatePoint(default, form).Should().Be(new Point(16, 16));
            form.FindControl<TextBlock>("lblText")!.Bounds.Should().Be(new Rect(10, 10, 456, 105));
            form.FindControl<Border>("pbxDonate")!.Bounds.Should().Be(new Rect(12, 137, 452, 56));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormOpenDirectory_should_construct_with_the_original_controls_and_keys()
    {
        using AppSettingsTestScope settings = new();
        using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);

        form.FindControl<ComboBox>("_NO_TRANSLATE_Directory").Should().NotBeNull();
        form.FindControl<Button>("Load").Should().NotBeNull();
        form.FindControl<Button>("folderBrowserButton").Should().NotBeNull();
        Button goUp = form.FindControl<Button>("folderGoUpButton")!;
        goUp.Should().NotBeNull();
        ToolTip.GetShowDelay(goUp).Should().Be(100);

        ITranslation translation = Substitute.For<ITranslation>();
        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "$this", "Text", "Open local repository");
        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "label1", "Text", "&Directory:");
        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "Load", "Text", "Open");
        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "folderBrowserButton", "Text", "&Browse...");
        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "folderGoUpButton", "toolTip1", "Go to parent directory...");
        translation.Received(1).AddTranslationItem(nameof(FormOpenDirectory), "toolTip1", "ToolTipTitle", "Help");
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("", "Help", "Go to parent directory...")]
    [TestCase("German", "Hilfe", "Gehe zum übergeordneten Verzeichnis...")]
    public async Task FormOpenDirectory_should_show_the_help_title_with_the_original_tooltip_translation(string language, string title, string text)
    {
        using TranslationTestScope translation = new(language);
        using FormOpenDirectory form = new();
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Button goUp = form.FindControl<Button>("folderGoUpButton")!;
            TaskCompletionSource opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
            goUp.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToolTip.IsOpenProperty && ToolTip.GetIsOpen(goUp))
                {
                    opening.TrySetResult();
                }
            };

            Point center = goUp.TranslatePoint(new Point(goUp.Bounds.Width / 2, goUp.Bounds.Height / 2), form)!.Value;
            form.MouseMove(center);
            await opening.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Dispatcher.UIThread.RunJobs();

            ToolTip popup = ToolTip.GetTip(goUp).Should().BeOfType<ToolTip>().Subject;
            popup.GetVisualDescendants().OfType<TextBlock>().Select(textBlock => textBlock.Text)
                .Should().ContainInOrder(title, text);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormOpenDirectory_should_expire_the_go_up_hint_while_still_hovering()
    {
        FormOpenDirectory form = new();
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Button goUp = form.FindControl<Button>("folderGoUpButton")!;
            TaskCompletionSource opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            goUp.PropertyChanged += (_, e) =>
            {
                if (e.Property == ToolTip.IsOpenProperty)
                {
                    if (ToolTip.GetIsOpen(goUp))
                    {
                        opening.TrySetResult();
                    }
                    else if (opening.Task.IsCompleted)
                    {
                        closing.TrySetResult();
                    }
                }
            };

            Point center = goUp.TranslatePoint(new Point(goUp.Bounds.Width / 2, goUp.Bounds.Height / 2), form)!.Value;
            form.MouseMove(center);
            await opening.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Task winner = await Task.WhenAny(closing.Task, Task.Delay(TimeSpan.FromSeconds(3)));
            winner.Should().BeSameAs(closing.Task, "the Go Up hint should expire with the pointer stationary");
            goUp.IsPointerOver.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormOpenDirectory_should_match_native_96_dpi_runtime_geometry()
    {
        FormOpenDirectory form = new();

        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            form.ClientSize.Should().Be(new Size(615, 77));
            form.FindControl<Label>("label1")!.Bounds.Should().Be(new Rect(13, 13, 58, 15));
            form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!.Bounds.Should().Be(new Rect(85, 9, 360, 23));
            form.FindControl<Button>("folderGoUpButton")!.Bounds.Should().Be(new Rect(448, 7, 26, 25));
            form.FindControl<Button>("folderBrowserButton")!.Bounds.Should().Be(new Rect(477, 7, 135, 25));
            form.FindControl<Button>("Load")!.Bounds.Should().Be(new Rect(448, 39, 164, 25));
            form.FindControl<Button>("folderBrowserButton")!.GetVisualDescendants().OfType<Border>().Should().ContainSingle(border => border.Name == "PART_NativeButtonChrome");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormOpenDirectory_should_reject_a_non_repository_path()
    {
        IGitExecutorProvider executorProvider = Substitute.For<IGitExecutorProvider>();
        ILocalRepositoryManager localRepositoryManager = Substitute.For<ILocalRepositoryManager>();

        string missing = Path.Combine(Path.GetTempPath(), $"ge-open-{Guid.NewGuid():N}");

        FormOpenDirectory.TestAccessor.OpenGitRepository(executorProvider, missing, localRepositoryManager)
            .Should().BeNull();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accepted")]
    [TestCase("edited")]
    [TestCase("closed")]
    [TestCase("repeated")]
    [TestCase("canceled")]
    public void FormOpenDirectory_folder_picker_should_block_browse_input(string change)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper chosen = new("picked-directory");
        IGitExecutorProvider executors = new GitExecutorProvider(new GitDirectoryResolver());
        using FormOpenDirectory form = new(executors, currentModule: null);
        ComboBox path = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
        Button browse = form.FindControl<Button>("folderBrowserButton")!;
        string previousPath = Path.Combine(chosen.TemporaryPath, "start");
        Directory.CreateDirectory(previousPath);
        string? startingFolder = null;
        string? draftDuringPicker = null;
        int launches = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialDirectory =>
        {
            startingFolder = initialDirectory;
            if (++launches != 1)
            {
                return null;
            }

            switch (change)
            {
                case "edited":
                    form.TypeText(path, "newly typed path");
                    break;
                case "closed":
                    form.Close();
                    break;
                case "repeated":
                    form.ClickControl(browse);
                    break;
            }

            draftDuringPicker = path.Text;
            return change == "canceled" ? null : chosen.Module.WorkingDir;
        });

        form.Show();
        path.Text = previousPath;
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(browse);

        launches.Should().Be(1);
        startingFolder.Should().Be(previousPath);
        draftDuringPicker.Should().Be(previousPath);
        string expected = change is "closed" or "canceled" ? previousPath : chosen.Module.WorkingDir;
        Path.TrimEndingDirectorySeparator(path.Text!).Should().Be(Path.TrimEndingDirectorySeparator(expected));
        form.IsVisible.Should().Be(change == "canceled");
    }

    [AvaloniaTest]
    public void FormOpenDirectory_should_report_only_one_invalid_path_per_enter_press()
    {
        using AppSettingsTestScope settings = new();
        using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousHost = hostField.GetValue(null);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox directory = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
            TextBox editor = directory.GetVisualDescendants().OfType<TextBox>()
                .Single(candidate => candidate.Name == "PART_EditableTextBox");
            editor.Focus();
            directory.Text = Path.Combine(Path.GetTempPath(), $"unavailable-repository-{Guid.NewGuid():N}");
            Dispatcher.UIThread.RunJobs();

            form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            form.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            messages.Received(1).Show(form, "The selected directory is not a valid git repository.",
                TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error,
                WinFormsShims.MessageBoxDefaultButton.Button1);
            form.IsVisible.Should().BeTrue();
            directory.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            form.Close();
            hostField.SetValue(null, previousHost);
        }
    }

    [AvaloniaTest]
    public async Task FormOpenDirectory_should_preserve_directory_order_and_remove_duplicates()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DefaultCloneDestinationPath.Value = string.Empty;
        string first = Path.Combine(Path.GetTempPath(), "ge-first");
        string second = Path.Combine(Path.GetTempPath(), "ge-second");
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new(first), new(first), new(second)]);
        (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
            .Should().Equal(first, first, second);

        using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox directory = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
            IEnumerable<string> directories = directory.Items.Cast<string>();
            directories.Should().ContainInOrder(first, second);
            directories.Count(path => path == first).Should().Be(1);
            directory.SelectedItem.Should().Be(first);
            directory.Text.Should().Be(first);
            directory.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormOpenDirectory_should_navigate_to_the_parent_and_update_parent_availability()
    {
        using AppSettingsTestScope settings = new();
        using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("GitExtensions.OpenDirectory-");
        try
        {
            DirectoryInfo child = temporary.CreateSubdirectory("nested");
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox directory = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
            Button goUp = form.FindControl<Button>("folderGoUpButton")!;
            directory.Text = child.FullName;
            goUp.IsEnabled.Should().BeTrue();
            Point location = goUp.TranslatePoint(new Point(goUp.Bounds.Width / 2, goUp.Bounds.Height / 2), form)!.Value;
            form.MouseDown(location, MouseButton.Left);
            form.MouseUp(location, MouseButton.Left);
            directory.Text.Should().Be(temporary.FullName.EnsureTrailingPathSeparator());

            directory.Text = Path.GetTempPath();
            goUp.IsEnabled.Should().BeTrue();

            directory.Text = Path.Combine(temporary.FullName, "missing");
            goUp.IsEnabled.Should().BeFalse();
        }
        finally
        {
            form.Close();
            TestDirectory.Delete(temporary.FullName);
        }
    }

    [AvaloniaTest]
    public async Task FormOpenDirectory_should_show_the_end_of_a_long_selected_directory()
    {
        using AppSettingsTestScope settings = new();
        string path = Path.Combine(Path.GetTempPath(), new string('w', 110), "repository");
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new(path)]);
        using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            ComboBox directory = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
            TextBox editor = directory.GetVisualDescendants().OfType<TextBox>().Single();
            ScrollViewer scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().Single();
            editor.SelectedText.Should().Be(editor.Text);
            scroll.Extent.Width.Should().BeGreaterThan(scroll.Viewport.Width);
            scroll.Offset.X.Should().BeApproximately(scroll.Extent.Width - scroll.Viewport.Width, 1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormOpenDirectory_should_offer_filesystem_suggestions_without_replacing_recent_history()
    {
        using AppSettingsTestScope settings = new();
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("GitExtensions.OpenDirectory-");
        try
        {
            DirectoryInfo folder = temporary.CreateSubdirectory("project");
            DirectoryInfo second = temporary.CreateSubdirectory("proposal");
            DirectoryInfo unrelated = temporary.CreateSubdirectory("unrelated");
            File.WriteAllText(Path.Combine(temporary.FullName, "profile.txt"), string.Empty);
            string recent = Path.Combine(temporary.FullName, "recently-opened");
            await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new(recent)]);
            using FormOpenDirectory form = new(Substitute.For<IGitExecutorProvider>(), currentModule: null);
            form.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                ComboBox directory = form.FindControl<ComboBox>("_NO_TRANSLATE_Directory")!;
                TextBox editor = directory.GetVisualDescendants().OfType<TextBox>().Single();
                editor.Focus().Should().BeTrue();
                editor.SelectAll();
                string prefix = Path.Combine(temporary.FullName, "pro");
                form.KeyTextInput(prefix);

                ListBox suggestions = await WaitForSuggestions(2);
                Popup popup = directory.GetLogicalDescendants().OfType<Popup>().Single(popup => ReferenceEquals(popup.Child, suggestions));
                popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
                suggestions.FontFamily.Should().Be(editor.FontFamily);
                suggestions.FontSize.Should().Be(editor.FontSize);
                suggestions.Items.Cast<string>().Should().Equal(folder.FullName, second.FullName);
                directory.Text.Should().Be(folder.FullName);
                (editor.SelectionStart, editor.SelectionEnd).Should().Be((prefix.Length, folder.FullName.Length));
                directory.Items.Cast<string>().Should().Contain(recent).And.NotContain(folder.FullName);
                suggestions.SelectedIndex.Should().Be(-1);

                form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                directory.Text.Should().Be(folder.FullName);
                suggestions.SelectedIndex.Should().Be(0);
                form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                directory.Text.Should().Be(second.FullName);
                form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                directory.Text.Should().Be(second.FullName);

                Button goUp = form.FindControl<Button>("folderGoUpButton")!;
                Point center = goUp.TranslatePoint(new Point(goUp.Bounds.Width / 2, goUp.Bounds.Height / 2), form)!.Value;
                form.MouseDown(center, MouseButton.Left);
                form.MouseUp(center, MouseButton.Left);

                suggestions = await WaitForSuggestions(3);
                suggestions.Items.Cast<string>().Should().Equal(folder.FullName, second.FullName, unrelated.FullName);
                directory.Text.Should().Be(temporary.FullName.EnsureTrailingPathSeparator());
                directory.Items.Cast<string>().Should().Contain(recent).And.NotContain(folder.FullName);

                form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                directory.Text.Should().Be(second.FullName);
                form.IsVisible.Should().BeTrue("accepting a suggestion keeps the Open action available");

                async Task<ListBox> WaitForSuggestions(int count)
                {
                    for (int attempt = 0; attempt < 300; attempt++)
                    {
                        Dispatcher.UIThread.RunJobs();
                        if (directory.GetLogicalDescendants().OfType<Popup>().FirstOrDefault(popup =>
                                popup.IsOpen && ReferenceEquals(popup.PlacementTarget, editor))?.Child is ListBox list && list.ItemCount == count)
                        {
                            return list;
                        }

                        await Task.Delay(10);
                    }

                    throw new AssertionException("The directory editor never showed filesystem suggestions.");
                }
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            TestDirectory.Delete(temporary.FullName);
        }
    }

    private static void AssertBoundsRelativeTo(Control control, Visual relativeTo, double x, double y, double width, double height)
    {
        Point origin = control.TranslatePoint(default, relativeTo)
            ?? throw new InvalidOperationException($"Could not translate {control.Name} into {relativeTo}.");
        new Rect(origin, control.Bounds.Size).Should().Be(new Rect(x, y, width, height));
    }
}
