using System.ComponentModel.Design;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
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
using GitUI.Theming;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class StashTests
{
    private static readonly ObjectId HeadId = ObjectId.Parse("1111111111111111111111111111111111111111");
    private static readonly ObjectId StashParentId = ObjectId.Parse("2222222222222222222222222222222222222222");
    private static readonly ObjectId StashId = ObjectId.Parse("3333333333333333333333333333333333333333");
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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.StashTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormStash_should_construct_and_use_existing_translation_keys()
    {
        FormStash form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormStash), "$this", "Text", "Stash");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "Apply", "Text", "&Apply Selected Stash");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "Clear", "Text", "&Drop Selected Stash");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "Stash", "Text", "S&tash all changes");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "StashKeepIndex", "Text", "&Keep index");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "StashSelectedFiles", "Text", "Stash &selected changes");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "Stashes", "ToolTipText", "Select a stash");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "_currentWorkingDirChanges", "Text", "Current working directory changes");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "_noStashes", "Text", "There are no stashes.");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "chkIncludeUntrackedFiles", "Text", "&Include untracked files");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "messageLabel", "Text", "&Message:");
        translation.Received(1).AddTranslationItem(nameof(FormStash), "showToolStripLabel", "Text", "S&how:");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    public void FormStash_should_cancel_on_escape_when_no_child_surface_consumes_it()
    {
        FormStash form = new();

        form.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Escape
        });

        form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.Cancel);
    }

    [AvaloniaTest]
    [Category("P8_6i")]
    public void FormStash_message_should_keep_source_info_background_when_focused()
    {
        AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetStashes(false).Returns([]);
        module.GetAllChangedFiles().Returns([]);
        module.RevParse("HEAD").Returns(HeadId);

        FormStash form = new(commands) { RequestedThemeVariant = ThemeVariant.Light };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            TextBox message = form.StashMessage;
            message.Focus();
            Dispatcher.UIThread.RunJobs();

            Border border = message.GetVisualDescendants()
                .OfType<Border>().Single(item => item.Name == "PART_BorderElement");
            border.Background.Should().BeOfType<SolidColorBrush>().Which.Color
                .Should().Be(Color.FromRgb(255, 255, 225));
            border.BorderThickness.Should().Be(default(Thickness));

            Border buttonChrome = form.Stash.GetVisualDescendants()
                .OfType<Border>().Single(item => item.Name == "PART_NativeButtonChrome");
            buttonChrome.CornerRadius.Should().Be(new CornerRadius(4));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormStash_should_apply_the_source_dropdown_width_bounds(bool longEntry)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetStashes(false).Returns([new GitStash(0, longEntry ? new string('W', 200) : "work")]);
        using FormStash form = new(commands);
        Popup? popup = null;
        form.Stashes.TemplateApplied += (_, e) => popup = e.NameScope.Find<Popup>("PART_Popup");
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.Stashes.ItemCount == 2 && form.Stashes.IsEnabled);
            form.UpdateLayout();
            form.Stashes.IsDropDownOpen = true;
            await WaitUntilAsync(() => popup?.IsOpen == true);
            Dispatcher.UIThread.RunJobs();

            double limit = form.FindControl<Control>("splitContainer1")!.Bounds.Width
                - (2 * form.FindControl<Label>("showToolStripLabel")!.Bounds.Width);
            double expectedWidth = longEntry ? limit : form.Stashes.Bounds.Width;
            popup!.Width.Should().BeApproximately(expectedWidth, 1);
        }
        finally
        {
            form.Stashes.IsDropDownOpen = false;
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormStash_should_let_the_selector_reach_the_new_toolbar_edge_after_the_split_moves()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetStashes(false).Returns([]);
        using FormStash form = new(commands);
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.Stashes.ItemCount == 1 && form.Stashes.IsEnabled);
            Grid split = form.FindControl<Grid>("splitContainer1")!;
            split.ColumnDefinitions[0].Width = new GridLength(420);
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            double toolbarWidth = form.FindControl<Grid>("toolStrip1")!.Bounds.Width;
            double captionWidth = form.FindControl<Label>("showToolStripLabel")!.Bounds.Width;
            form.Stashes.Bounds.Width.Should().BeApproximately(toolbarWidth - captionWidth - 5, 1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormStash_should_close_when_escape_is_released_in_the_file_viewer(bool modal)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetStashes(false).Returns([]);
        using FormStash form = new(commands);
        Window? owner = modal ? new Window() : null;
        try
        {
            Task? closed = null;
            if (owner is not null)
            {
                owner.Show();
                closed = ((Window)form).ShowDialog(owner);
            }
            else
            {
                form.Show();
            }

            await WaitUntilAsync(() => form.Stashes.ItemCount == 1 && form.Stashes.IsEnabled);
            form.View.TextEditor.TextArea.Focus().Should().BeTrue();

            form.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);

            form.IsVisible.Should().BeFalse();
            form.DialogResult.Should().Be(modal
                ? GitExtensions.Shims.WinForms.DialogResult.Cancel
                : GitExtensions.Shims.WinForms.DialogResult.None);
            if (closed is not null)
            {
                await closed;
            }
        }
        finally
        {
            form.Close();
            owner?.Close();
        }
    }

    [AvaloniaTest]
    public void FormStash_should_close_the_stash_dropdown_before_cancelling_on_escape()
    {
        FormStash form = new();
        form.Stashes.IsDropDownOpen = true;

        form.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = Key.Escape
        });

        form.Stashes.IsDropDownOpen.Should().BeFalse();
        form.DialogResult.Should().Be(GitExtensions.Shims.WinForms.DialogResult.None);
    }

    [AvaloniaTest]
    [TestCase(12)]
    [TestCase(24)]
    public async Task FormStash_should_keep_the_source_left_width_minimum_and_fit_intrinsic_equal_column_contents(int fontSize)
    {
        FormStash form = new(CreateCommands().Commands);
        try
        {
            form.Show();
            await WaitUntilAsync(() => !form.Loading.IsVisible);
            form.StashKeepIndex.FontSize = fontSize;
            form.chkIncludeUntrackedFiles.FontSize = fontSize;
            form.StashKeepIndex.Content = "Keep a translated index";
            form.chkIncludeUntrackedFiles.Content = "Include the translated untracked files";
            System.Reflection.MethodInfo measure = typeof(FormStash).GetMethod(
                "SetMinimumStashPanelWidth", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("The source minimum stash-panel sizing route is absent.");
            measure.Invoke(form, null);
            Grid split = form.FindControl<Grid>("splitContainer1")!;
            Grid table = form.FindControl<Grid>("tableLayoutPanel1")!;
            double firstWidth = split.ColumnDefinitions[0].Width.Value;

            firstWidth.Should().BeGreaterThanOrEqualTo(280);
            form.StashKeepIndex.DesiredSize.Width.Should().BeGreaterThan(0);
            form.chkIncludeUntrackedFiles.DesiredSize.Width.Should().BeGreaterThan(0);
            form.StashKeepIndex.Width.Should().Be(double.NaN);
            form.chkIncludeUntrackedFiles.Width.Should().Be(double.NaN);
            table.ColumnDefinitions.Should().OnlyContain(column => column.Width.IsStar);
            firstWidth.Should().BeGreaterThanOrEqualTo(2 * form.StashKeepIndex.DesiredSize.Width);
            firstWidth.Should().BeGreaterThanOrEqualTo(2 * form.chkIncludeUntrackedFiles.DesiredSize.Width);

            measure.Invoke(form, null);
            split.ColumnDefinitions[0].Width.Value.Should().Be(firstWidth, "preferred size must not grow from the previous client allocation");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(9)]
    [TestCase(12)]
    [TestCase(24)]
    public void FormStash_should_fit_the_buttons_at_larger_text_sizes(int fontSizeInPoints)
    {
        GitExtensions.Shims.WinForms.Font originalFont = AppSettings.Font;
        FormStash? form = null;
        try
        {
            AppSettings.Font = new GitExtensions.Shims.WinForms.Font(originalFont.Name, fontSizeInPoints);
            AvaloniaFontSettings.ApplyAppSettings();
            form = new(CreateCommands().Commands);
            form.Show();
            Dispatcher.UIThread.RunJobs();

            FormStash.TestAccessor accessor = form.GetTestAccessor();
            Grid buttonsAndOptions = accessor.ButtonsAndOptions;
            Controls children = buttonsAndOptions.Children;
            foreach (Control child in children)
            {
                child.Bounds.Right.Should().BeLessThanOrEqualTo(buttonsAndOptions.Bounds.Width);
                child.Bounds.Bottom.Should().BeLessThanOrEqualTo(buttonsAndOptions.Bounds.Height);
            }

            double previousBottom = children.Where(child => Grid.GetRow(child) == 0).Max(child => child.Bounds.Bottom);
            Button[] buttons = [accessor.StashAll, accessor.StashSelected, accessor.Drop, accessor.ApplySelected];
            foreach (Button button in buttons)
            {
                button.FontSize.Should().Be(AvaloniaFontSettings.ToDeviceIndependentPixels(fontSizeInPoints));
                button.Bounds.Top.Should().BeGreaterThanOrEqualTo(previousBottom);
                previousBottom = button.Bounds.Bottom;

                button.Measure(Size.Infinity);
                button.Bounds.Height.Should().BeGreaterThanOrEqualTo(Math.Max(25, button.DesiredSize.Height - button.Margin.Top - button.Margin.Bottom));
                button.Bounds.Width.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right);
            }
        }
        finally
        {
            form?.Close();
            AppSettings.Font = originalFont;
            AvaloniaFontSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public async Task FormStash_should_show_worktree_changes_and_stash_selected_files()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        GitItemStatus staged = new("staged.txt") { IsTracked = true, Staged = StagedStatus.Index };
        GitItemStatus unstaged = new("unstaged.txt") { IsTracked = true, Staged = StagedStatus.WorkTree };
        module.GetStashes(false).Returns([]);
        module.GetAllChangedFiles().Returns([staged, unstaged]);
        module.RevParse("HEAD").Returns(HeadId);

        FormStash form = new(commands);
        form.Show();
        await WaitUntilAsync(() =>
            !form.Loading.IsVisible
            && form.Stashed.GitItemStatuses.Count == 2
            && form.StashSelectedFiles.IsEnabled);

        form.Stashes.SelectedIndex.Should().Be(0);
        form.StashMessage.IsReadOnly.Should().BeFalse();
        form.Clear.IsEnabled.Should().BeFalse();
        form.Apply.IsEnabled.Should().BeFalse();
        form.StashSelectedFiles.IsEnabled.Should().BeTrue("the first changed file is selected automatically");
        form.Stashed.FindControl<Button>("btnRefresh")!.IsVisible.Should().BeTrue();
        form.Stashed.FindControl<Button>("btnRefresh")!.IsEnabled.Should().BeTrue();
        form.Stashed.FindControl<MenuItem>("tsmiShowSkipWorktreeFiles")!.IsEnabled.Should().BeTrue();
        form.Stashed.FindControl<MenuItem>("tsmiShowUntrackedFiles")!.IsEnabled.Should().BeTrue();
        form.Stashed.FindControl<TextBlock>("lblSplitter")!.Height.Should().Be(0);

        form.StashSelectedFiles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        commands.Received(1).StashSave(
            form,
            Arg.Any<bool>(),
            Arg.Any<bool>(),
            Arg.Any<string>(),
            Arg.Is<IReadOnlyList<string>>(files => files.SequenceEqual(new[] { "unstaged.txt" })));
        form.Close();
    }

    [AvaloniaTest]
    public async Task FormStash_manage_mode_should_select_and_display_the_latest_stash()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        GitStash stash = new(0, "saved work");
        GitItemStatus item = new("saved.txt") { IsTracked = true };
        module.GetStashes(false).Returns([stash]);
        module.GetStashDiffFiles(stash.Name).Returns([item]);
        module.RevParse(stash.Name + "^").Returns(StashParentId);
        module.RevParse(stash.Name).Returns(StashId);

        FormStash form = new(commands) { ManageStashes = true };
        form.Show();
        await WaitUntilAsync(() =>
            !form.Loading.IsVisible
            && form.Stashed.GitItemStatuses.Count == 1
            && form.View.TextEditor.Text.Contains("diff --git", StringComparison.Ordinal));

        form.Stashes.SelectedIndex.Should().Be(1);
        form.StashMessage.Text.Should().Be("saved work");
        form.Clear.IsEnabled.Should().BeTrue();
        form.Apply.IsEnabled.Should().BeTrue();
        form.View.TextEditor.Text.Should().Contain("diff --git");
        form.Close();
    }

    [AvaloniaTest]
    public async Task FormStash_should_show_the_original_status_under_an_empty_index_group()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        File.AppendAllText(trackedFile, "unstaged change\n");

        FormStash form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            TreeView files = form.Stashed.FindControl<TreeView>("tvDiffFiles")!;
            await WaitUntilAsync(() => !form.Loading.IsVisible
                && files.ContainerFromIndex(1) is TreeViewItem
                && form.Stashed.SelectedItem?.Item.Name == "tracked.txt"
                && form.View.TextEditor.Text.Contains("unstaged change", StringComparison.Ordinal));

            TreeViewItem index = files.ContainerFromIndex(1).Should().BeOfType<TreeViewItem>().Which;
            index.IsExpanded.Should().BeFalse();
            index.ItemCount.Should().Be(1);
            index.Focus().Should().BeTrue();
            form.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            index.IsExpanded.Should().BeTrue();
            TreeViewItem noChanges = index.ContainerFromIndex(0).Should().BeOfType<TreeViewItem>().Which;
            noChanges.GetVisualDescendants().OfType<TextBlock>()
                .Should().Contain(label => label.IsEffectivelyVisible && label.Text == "- No changes -");
            form.Stashed.GitItemStatuses.Should().ContainSingle(item => item.Name == "tracked.txt");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormStash_should_inspect_a_real_repository_stash()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        File.AppendAllText(trackedFile, "stashed line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("stash") { "push", "-m", "saved work".Quote() });

        GitUICommands commands = new(_serviceContainer, module);
        FormStash form = new(commands) { ManageStashes = true };
        try
        {
            form.Show();
            await WaitUntilAsync(() =>
                !form.Loading.IsVisible
                && form.Stashes.SelectedIndex == 1
                && form.Stashed.GitItemStatuses.Count == 1
                && form.View.TextEditor.Text.Contains("stashed line", StringComparison.Ordinal));

            form.StashMessage.Text.Should().Contain("saved work");
            form.Stashed.GitItemStatuses.Should().ContainSingle(item => item.Name == "tracked.txt");
            form.CaptureRenderedFrame().Should().NotBeNull("the real stash-management dialog should render headlessly");
        }
        finally
        {
            form.Close();
        }
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetSingleDiffAsync(
                Arg.Any<ObjectId>(),
                Arg.Any<ObjectId>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string>(),
                Arg.Any<Encoding>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<bool>(),
                Arg.Any<IGitCommandConfiguration>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(Patch?, string?)>((
                new Patch(
                    "diff --git a/file b/file",
                    null,
                    PatchFileType.Text,
                    "file",
                    "file",
                    PatchChangeType.ChangeFile,
                    "diff --git a/file b/file\n-old\n+new\n"),
                null)));

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        return (commands, module);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the stash list and selected diff should load before the timeout");
    }
}
