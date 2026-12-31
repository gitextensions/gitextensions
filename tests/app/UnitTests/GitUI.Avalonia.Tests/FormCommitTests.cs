using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUI.Hotkey;
using GitUI.ScriptsEngine;
using GitUI.SpellChecker;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using ToolStripMenuItem = GitUI.Compat.WinFormsControls.ToolStripMenuItem;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class FormCommitTests
{
    private const string FeatCommitTypeForTest = "feat";

    private string _originalApplicationExecutablePath = null!;
    private string _originalWorkingDirectory = null!;
    private AppSettingsTestScope _settingsScope = null!;
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;

    [AvaloniaTest]
    public async Task Commit_input_should_amend_the_committed_tree_and_reopen_its_message_history()
    {
        const string originalMessage = "Input-driven initial commit";
        const string amendedMessage = "Input-driven amended commit";
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CommitDialogShowOnlyMyMessages.Value = false;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        ObjectId baseCommit = module.GetCurrentCheckout();
        ObjectId? firstCommit = null;

        using (FormCommit form = new(new GitUICommands(_serviceContainer, module)))
        {
            form.Show();
            try
            {
                FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
                FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
                Button stageAll = form.FindControl<Button>("toolStageAllItem")!;
                await WaitForCountsAsync(unstaged, 2, staged, 0);
                form.UpdateLayout();
                form.ClickControl(stageAll);
                await WaitForCountsAsync(unstaged, 0, staged, 2);
                await WriteCommitAsync(form, originalMessage, baseCommit);
                firstCommit = module.GetCurrentCheckout();
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }

        using (FormCommit form = new(new GitUICommands(_serviceContainer, module)))
        {
            form.Show();
            try
            {
                CheckBox amend = form.GetTestAccessor().Amend;
                await WaitUntilAsync(() => amend.IsEnabled);
                form.UpdateLayout();
                form.ClickControl(amend);
                amend.IsChecked.Should().BeTrue();
                await WaitUntilAsync(() => form.GetTestAccessor().Message.Text.Contains(originalMessage, StringComparison.Ordinal));
                using IDisposable confirmation = Window.WindowOpenedEvent.AddClassHandler<Window>((dialog, _) =>
                {
                    if (dialog.Classes.Contains("gitextensions-task-dialog"))
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            Button yes = dialog.GetVisualDescendants().OfType<Button>().Single(button =>
                                button.Content is AccessText label && label.Text == "Yes");
                            dialog.ClickControl(yes);
                        });
                    }
                });
                await WriteCommitAsync(form, amendedMessage, firstCommit);
                module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false)
                    .Subject.Should().Be(amendedMessage);
                module.RevParse("HEAD^").Should().Be(baseCommit);
                module.GetAllChangedFilesWithSubmodulesStatus().Should().BeEmpty();
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }

        const string templateCaption = "Parity input template";
        const string templateText = "Template subject\n\nTemplate body";
        CommitTemplateItem.SaveToSettings([new CommitTemplateItem(templateCaption, templateText, icon: null, isRegex: false)]);
        using FormCommit reopened = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 820 };
        reopened.Show();
        try
        {
            DropDownButton history = reopened.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!;
            reopened.UpdateLayout();
            reopened.ClickControl(history);
            MenuFlyout flyout = (MenuFlyout)history.Flyout!;
            await WaitUntilAsync(() => flyout.IsOpen && flyout.Items.OfType<MenuItem>().Any(item => Equals(item.Tag, amendedMessage)));
            MenuItem entry = flyout.Items.OfType<MenuItem>().First(item => Equals(item.Tag, amendedMessage));
            ClickMenuItem(entry);
            reopened.GetTestAccessor().Message.Text.Should().Be(amendedMessage);
        }
        finally
        {
            reopened.Close();
            await reopened.WaitForClosePersistenceAsync();
        }

        using FormCommit templateForm = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 820 };
        templateForm.Show();
        try
        {
            DropDownButton templates = templateForm.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!;
            templateForm.UpdateLayout();
            templateForm.ClickControl(templates);
            MenuFlyout templateFlyout = (MenuFlyout)templates.Flyout!;
            await WaitUntilAsync(() => templateFlyout.IsOpen);
            MenuItem template = templateFlyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, templateCaption));
            await WaitUntilAsync(() => TopLevel.GetTopLevel(template) is TopLevel popup
                && template.TranslatePoint(template.Bounds.Center - template.Bounds.Position, popup) is not null,
                () => $"the saved template should be realized in the open menu, focus: {templateForm.FocusManager?.GetFocusedElement()}, item parent: {template.Parent}");
            ClickMenuItem(template);
            templateForm.GetTestAccessor().Message.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Should().Be(templateText);
        }
        finally
        {
            templateForm.Close();
            await templateForm.WaitForClosePersistenceAsync();
        }

        return;

        static void ClickMenuItem(MenuItem item)
        {
            TopLevel popup = TopLevel.GetTopLevel(item)!;
            Point point = item.TranslatePoint(item.Bounds.Center - item.Bounds.Position, popup)!.Value;
            popup.MouseDown(point, MouseButton.Left);
            popup.MouseUp(point, MouseButton.Left);
        }

        async Task WriteCommitAsync(FormCommit form, string message, ObjectId? previous)
        {
            EditNetSpell editor = form.GetTestAccessor().Message;
            TextBox input = editor.GetVisualDescendants().OfType<TextBox>().Single();
            form.ClickControl(input);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(message);
            editor.Text.Should().Be(message);
            Button commit = form.FindControl<Button>("Commit")!;
            await WaitUntilAsync(() => commit.IsEnabled);
            form.ClickControl(commit);
            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() != previous);
        }
    }

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _settingsScope = new AppSettingsTestScope();
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        _originalApplicationExecutablePath = settingsAccessor.ApplicationExecutablePath;
        settingsAccessor.ApplicationExecutablePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GitExtensions.Avalonia.exe");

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
        WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost { Result = WinFormsShims.DialogResult.Yes };

        _originalWorkingDirectory = Directory.GetCurrentDirectory();
        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            AppSettings.GetTestAccessor().ApplicationExecutablePath = _originalApplicationExecutablePath;
            _serviceContainer.Dispose();
            Directory.SetCurrentDirectory(_originalWorkingDirectory);
            TestDirectory.Delete(_workingDirectory);
        }
        finally
        {
            _settingsScope.Dispose();
        }
    }

    [AvaloniaTest]
    [TestCase(WindowState.Normal)]
    [TestCase(WindowState.Maximized)]
    public void Commit_should_request_the_saved_bounds_before_opening(WindowState state)
    {
        GitModule module = CreateCleanRepository();
        WindowPositionList positions = WindowPositionList.Load()!;
        positions.AddOrUpdate(new WindowPosition(new System.Drawing.Rectangle(20, 30, 1420, 810), 96, state, nameof(FormCommit)));
        positions.Save();
        _settingsScope.ReloadWindowPositions();

        using FormCommit form = new(new GitUICommands(_serviceContainer, module));

        form.IsVisible.Should().BeFalse();
        form.Width.Should().Be(1420);
        form.Height.Should().Be(810);
        form.WindowState.Should().Be(state);
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task FormCommit_should_save_draft_and_splitters_only_when_visible_at_close(bool show, bool hideBeforeClose)
    {
        const string originalDraft = "The saved draft";
        const string editedDraft = "The updated draft";
        const string splitterSizeKey = "splitMain_Size";
        GitModule module = CreateCleanRepository();
        string draftPath = Path.Combine(module.WorkingDirGitDir, "COMMITMESSAGE");
        await File.WriteAllTextAsync(draftPath, originalDraft, module.CommitEncoding);

        GitCommands.AppSettingsPath settings = new("CommitDialog");
        string? originalSize = settings.GetValue(splitterSizeKey);
        bool visibleAtClose = show && !hideBeforeClose;
        try
        {
            FormCommit form = new(new GitUICommands(_serviceContainer, module));
            FormCommit.TestAccessor accessor = form.GetTestAccessor();
            try
            {
                if (show)
                {
                    form.Show();
                    await WaitUntilAsync(() => accessor.Message.Text == originalDraft);
                    form.UpdateLayout();
                }

                accessor.Message.Text = editedDraft;
                if (hideBeforeClose)
                {
                    form.Hide();
                }

                form.IsVisible.Should().Be(visibleAtClose);
                settings.SetValue(splitterSizeKey, null);
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }

            string draft = await File.ReadAllTextAsync(draftPath, module.CommitEncoding);
            draft.Should().Be(visibleAtClose ? editedDraft : originalDraft);
            (settings.GetValue(splitterSizeKey) is not null).Should().Be(visibleAtClose);
        }
        finally
        {
            settings.SetValue(splitterSizeKey, originalSize);
        }
    }

    [AvaloniaTest]
    public async Task Commit_splitter_should_retry_saved_distance_after_the_real_window_reaches_its_final_size()
    {
        GitModule module = CreateCleanRepository();
        GitCommands.AppSettingsPath settings = new("CommitDialog");
        string[] names = ["splitMain", "splitLeft", "splitRight"];
        string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
        string[] keys = names.SelectMany(name => suffixes.Select(suffix => name + "_" + suffix)).ToArray();
        Dictionary<string, string?> previous = keys.ToDictionary(key => key, settings.GetValue);
        try
        {
            foreach (string key in keys)
            {
                settings.SetValue(key, null);
            }

            FormCommit first = new(new GitUICommands(_serviceContainer, module)) { Width = 1500, Height = 800 };
            first.Show();
            first.Width = 1500;
            first.Height = 800;
            Dispatcher.UIThread.RunJobs();
            first.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            first.UpdateLayout();
            Grid firstMain = first.FindControl<Grid>("splitMain")!;
            GridSplitter handle = firstMain.Children.OfType<GridSplitter>().Single();
            Avalonia.Point start = handle.TranslatePoint(new Avalonia.Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), first)!.Value;
            Avalonia.Point end = start + new Avalonia.Vector(1000 - firstMain.ColumnDefinitions[0].ActualWidth, 0);
            first.MouseMove(start);
            first.MouseDown(start, Avalonia.Input.MouseButton.Left);
            first.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
            first.MouseUp(end, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            first.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            first.UpdateLayout();
            firstMain.ColumnDefinitions[0].ActualWidth.Should().Be(1000);
            first.Close();
            await first.WaitForClosePersistenceAsync();
            settings.GetValue("splitMain_Distance").Should().Be("1000");

            File.Exists(_settingsScope.WindowPositionPath).Should().BeTrue();
            File.Delete(_settingsScope.WindowPositionPath);
            _settingsScope.ReloadWindowPositions();
            FormCommit restored = new(new GitUICommands(_serviceContainer, module));
            try
            {
                restored.Show();
                Dispatcher.UIThread.RunJobs();
                restored.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                restored.UpdateLayout();
                restored.FindControl<Grid>("splitMain")!.ColumnDefinitions[0].ActualWidth.Should().Be(397);
                restored.Width = 1500;
                Dispatcher.UIThread.RunJobs();
                restored.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                restored.UpdateLayout();
                restored.Bounds.Width.Should().Be(1500);
                restored.FindControl<Grid>("splitMain")!.Bounds.Width.Should().Be(1500);
                restored.FindControl<Grid>("splitMain")!.ColumnDefinitions[0].ActualWidth.Should().Be(1000);
            }
            finally
            {
                restored.Close();
                await restored.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            foreach ((string key, string? value) in previous)
            {
                settings.SetValue(key, value);
            }
        }
    }

    [AvaloniaTest]
    public async Task Commit_splitters_should_supply_fixed_panel_ratio_DPI_and_collapsed_state_from_production()
    {
        GitModule module = CreateCleanRepository();
        GitCommands.AppSettingsPath settings = new("CommitDialog");
        string[] names = ["splitMain", "splitLeft", "splitRight"];
        string[] suffixes = ["Size", "Distance", "Dpi", "FontSize", "Panel1Collapsed", "Panel2Collapsed"];
        Dictionary<string, string?> previous = names.SelectMany(name => suffixes.Select(suffix => name + "_" + suffix)).ToDictionary(key => key, settings.GetValue);
        try
        {
            foreach (string key in previous.Keys)
            {
                settings.SetValue(key, null);
            }

            settings.SetValue("splitMain_Size", "1800");
            settings.SetValue("splitMain_Distance", "600");
            settings.SetValue("splitMain_Dpi", "144");
            settings.SetValue("splitLeft_Size", "1000");
            settings.SetValue("splitLeft_Distance", "400");
            settings.SetValue("splitLeft_Dpi", "96");
            settings.SetValue("splitRight_Size", "1000");
            settings.SetValue("splitRight_Distance", "700");
            settings.SetValue("splitRight_Dpi", "96");
            FormCommit form = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 800 };
            try
            {
                form.Show();
                form.Width = 1200;
                form.Height = 800;
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Grid main = form.FindControl<Grid>("splitMain")!;
                Grid left = form.FindControl<Grid>("splitLeft")!;
                Grid right = form.FindControl<Grid>("splitRight")!;
                main.ColumnDefinitions[0].ActualWidth.Should().Be(400);
                left.RowDefinitions[0].ActualHeight.Should().Be(Convert.ToInt32(left.Bounds.Height * 400 / 1000));
                double previousSize = left.Bounds.Height;
                double previousDistance = left.RowDefinitions[0].ActualHeight;
                right.RowDefinitions[2].ActualHeight.Should().Be(288, "the source restores the fixed second panel using its saved size and splitter width");
                double fixedSecond = right.RowDefinitions[2].ActualHeight;
                form.Width += 200;
                form.Height += 150;
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                main.ColumnDefinitions[0].ActualWidth.Should().Be(400);
                right.RowDefinitions[2].ActualHeight.Should().Be(fixedSecond);
                left.RowDefinitions[0].ActualHeight.Should().Be(Math.Floor(previousDistance * left.Bounds.Height / previousSize));
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }

            settings.GetValue("splitMain_Dpi").Should().Be("96");
            settings.GetValue("splitMain_FontSize").Should().NotBeNullOrEmpty();
            settings.GetValue("splitMain_Panel1Collapsed").Should().Be("false");
            settings.SetValue("splitMain_Panel1Collapsed", "true");
            FormCommit collapsed = new(new GitUICommands(_serviceContainer, module));
            try
            {
                collapsed.Show();
                Dispatcher.UIThread.RunJobs();
                collapsed.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                collapsed.UpdateLayout();
                collapsed.FindControl<Grid>("splitLeft")!.IsVisible.Should().BeFalse();
            }
            finally
            {
                collapsed.Close();
                await collapsed.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            foreach ((string key, string? value) in previous)
            {
                settings.SetValue(key, value);
            }
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_construct_and_use_existing_translation_keys()
    {
        FormCommit form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCommit), "$this", "Text", "Commit");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "toolStageItem", "Text", "&Stage");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "toolUnstageItem", "Text", "&Unstage");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "commitStagedCountLabel", "Text", "Staged");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "Commit", "Text", "&Commit");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_commitAndPush", "Text", "Commit && &push");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_enterCommitMessage", "Text", "Please enter commit message");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_enterCommitMessageCaption", "Text", "Commit message");
        translation.Received(1).AddTranslationItem(
            nameof(FormCommit),
            "_mergeConflicts",
            "Text",
            "There are unresolved merge conflicts, solve merge conflicts before committing.");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_mergeConflictsCaption", "Text", "Merge conflicts");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_formTitle", "Text", "Commit to {0} ({1})");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_stageAll", "Text", "Stage all");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_unstageAll", "Text", "Unstage all");
        translation.Received(1).AddTranslationItem(nameof(FormCommit), "_wordWrapCommitMessageBody", "Text", "&Word wrap (except subject line)");

        Button stageAll = form.FindControl<Button>("toolStageAllItem")
            ?? throw new InvalidOperationException("Stage-all button was not created.");
        Button unstageAll = form.FindControl<Button>("toolUnstageAllItem")
            ?? throw new InvalidOperationException("Unstage-all button was not created.");
        ToolTip.GetTip(stageAll).Should().Be("Stage all");
        ToolTip.GetTip(unstageAll).Should().Be("Unstage all");
        Button commitAndPush = form.FindControl<Button>("CommitAndPush")
            ?? throw new InvalidOperationException("Commit-and-push button was not created.");
        commitAndPush.Content.Should().Be("Commit & _push");
        commitAndPush.IsEnabled.Should().BeTrue(
            "the original keeps commit actions enabled and validates their inputs only after invocation");

        form.FindControl<DropDownButton>("commitMessageToolStripMenuItem").Should().NotBeNull();
        form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem").Should().NotBeNull();
        form.FindControl<DropDownButton>("tsmiOptions").Should().NotBeNull();
        form.FindControl<CheckBox>("Amend").Should().NotBeNull();
        form.FindControl<CheckBox>("ResetAuthor").Should().NotBeNull();
        form.FindControl<CheckBox>("StageInSuperproject").Should().NotBeNull();
        form.FindControl<Button>("ResetSoft").Should().NotBeNull();
        form.FindControl<Button>("SolveMergeconflicts").Should().NotBeNull();

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    public async Task Lists_must_not_select_an_item_when_a_click_gives_the_focus_back([Values] bool byMouse, [Values] bool staged)
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList stagedList = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, stagedList, 0);
            if (staged)
            {
                form.FindControl<Button>("toolStageAllItem")!
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                await WaitForCountsAsync(unstaged, 0, stagedList, 2);
            }

            FileStatusList list = staged ? stagedList : unstaged;
            form.GetTestAccessor().Message.Focus();
            list.ClearSelected();
            list.HasSelection.Should().BeFalse();

            if (staged)
            {
                form.GetTestAccessor().RaiseStagedEnter(byMouse);
            }
            else
            {
                form.GetTestAccessor().RaiseUnstagedEnter(byMouse);
            }

            list.HasSelection.Should().Be(!byMouse,
                "the pointer click selects its hit item after the Enter notification, while keyboard Enter restores selection");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false, 2, 2)]
    [TestCase(true, 3, 3)]
    public async Task Unstage_button_should_report_rename_aware_batch_progress_from_the_real_index(bool rename, int maximum, int unstagedCount)
    {
        GitModule module = CreateCleanRepository();
        string second = Path.Combine(_workingDirectory, "second.txt");
        File.WriteAllText(second, "second file\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "second.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "second file".Quote() });
        if (rename)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("mv") { "tracked.txt", "renamed.txt" });
        }
        else
        {
            File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "modified\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        }

        File.AppendAllText(second, "modified\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "second.txt" });
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 0, staged, 2);
            staged.GitItemStatuses.Count(item => item.IsRenamed).Should().Be(rename ? 1 : 0);
            staged.SelectAll();
            await WaitUntilAsync(() => staged.SelectedGitItems.Count == 2);
            ProgressBar progress = form.FindControl<ProgressBar>("toolStripProgressBar1")!;
            List<(double Maximum, double Value, bool OnUIThread)> updates = [];
            progress.PropertyChanged += (_, _) =>
            {
                if (progress.IsVisible)
                {
                    updates.Add((progress.Maximum, progress.Value, Dispatcher.UIThread.CheckAccess()));
                }
            };
            Button unstage = form.FindControl<Button>("toolUnstageItem")!;
            unstage.IsEnabled.Should().BeTrue();
            unstage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, unstagedCount, staged, 0);
            await WaitUntilAsync(() => !progress.IsVisible);

            updates.Should().Contain(update => update.Maximum == maximum && update.Value == maximum - 1);
            updates.Should().OnlyContain(update => update.OnUIThread);
            progress.Maximum.Should().Be(maximum);
            progress.Value.Should().Be(maximum);
            module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached", "--name-only" }).Should().BeEmpty();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public Task Unstage_button_should_keep_a_wildcard_matching_neighbor_staged(bool previouslyTracked)
        => VerifyOnlySelectedFileIsUnstagedAsync("file[1].txt", "file1.txt", previouslyTracked);

    private async Task VerifyOnlySelectedFileIsUnstagedAsync(string selected, string other, bool previouslyTracked)
    {
        GitModule module = CreateCleanRepository();
        string selectedPath = Path.Combine(_workingDirectory, selected);
        string otherPath = Path.Combine(_workingDirectory, other);
        Directory.CreateDirectory(Path.GetDirectoryName(selectedPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(otherPath)!);
        GitArgumentBuilder addBoth = new("add", gitOptions: "--literal-pathspecs") { "--", selected.Quote(), other.Quote() };
        File.WriteAllText(selectedPath, "selected file");
        File.WriteAllText(otherPath, "other file");
        if (previouslyTracked)
        {
            module.GitExecutable.RunCommand(addBoth).Should().BeTrue();
            module.GitExecutable.RunCommand("commit --quiet -m tracked-paths").Should().BeTrue();
            File.AppendAllText(selectedPath, " changed");
            File.AppendAllText(otherPath, " changed");
        }

        module.GitExecutable.RunCommand(addBoth).Should().BeTrue();
        using FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 0, staged, 2);
            staged.SelectedGitItem = staged.GitItemStatuses.Single(item => item.Name == selected);
            await WaitUntilAsync(() => staged.SelectedGitItems.Select(item => item.Name).SequenceEqual([selected]));

            Button unstage = form.FindControl<Button>("toolUnstageItem")!;
            unstage.IsEnabled.Should().BeTrue();
            unstage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => staged.GitItemStatuses.Count < 2);
            module.GitExecutable.GetOutput("diff --cached --name-only -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal(other);
            staged.GitItemStatuses.Select(item => item.Name).Should().Equal(other);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormCommit_should_display_the_literal_name_of_a_flagged_file(bool skipWorktree)
    {
        GitModule module = CreateCleanRepository();
        const string fileName = "entrée.txt";
        string file = Path.Combine(_workingDirectory, fileName);
        File.WriteAllText(file, "baseline");
        module.SetSetting("core.quotepath", "true");
        module.GitExecutable.RunCommand("add -- .").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m tagged-path").Should().BeTrue();
        string flag = skipWorktree ? "--skip-worktree" : "--assume-unchanged";
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-index")
        {
            flag, "--", fileName.Quote(),
        }).Should().BeTrue();
        File.WriteAllText(file, "hidden draft");
        using FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            MenuItem show = unstaged.FindControl<MenuItem>(skipWorktree ? "tsmiShowSkipWorktreeFiles" : "tsmiShowAssumeUnchangedFiles")!;
            show.IsChecked = true;
            show.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            await WaitUntilAsync(() => unstaged.GitItemStatuses.Any(item => skipWorktree ? item.IsSkipWorktree : item.IsAssumeUnchanged));

            GitItemStatus flagged = unstaged.GitItemStatuses.Single(item => skipWorktree ? item.IsSkipWorktree : item.IsAssumeUnchanged);
            flagged.Name.Should().Be(fileName);
            unstaged.SelectedGitItem = flagged;
            await WaitUntilAsync(() => unstaged.SelectedGitItems is [GitItemStatus selected]
                && selected.Name == fileName && (skipWorktree ? selected.IsSkipWorktree : selected.IsAssumeUnchanged));
            unstaged.UpdateStatusOfMenuItems();
            MenuItem clear = unstaged.FindControl<MenuItem>(skipWorktree ? "tsmiSkipWorktree" : "tsmiAssumeUnchanged")!;
            clear.IsEnabled.Should().BeTrue();
            clear.IsVisible.Should().BeTrue();
            clear.IsChecked.Should().BeTrue();
            clear.IsChecked = false;
            clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            using CancellationTokenSource deadline = new(TestTimeouts.LongOperation);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            await WaitUntilAsync(() => unstaged.GitItemStatuses.Any(item => item.Name == fileName && item.IsChanged));

            module.GitExecutable.GetOutput("ls-files -v -z")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().BeEquivalentTo($"H {fileName}", "H tracked.txt");
            File.ReadAllText(file).Should().Be("hidden draft");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task Stage_button_should_display_preparation_and_completion_progress_for_the_real_index()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            unstaged.SelectAll();
            ProgressBar progress = form.FindControl<ProgressBar>("toolStripProgressBar1")!;
            List<(double Maximum, double Value, bool OnUIThread)> updates = [];
            progress.PropertyChanged += (_, _) =>
            {
                if (progress.IsVisible)
                {
                    updates.Add((progress.Maximum, progress.Value, Dispatcher.UIThread.CheckAccess()));
                }
            };

            Button stage = form.FindControl<Button>("toolStageItem")!;
            stage.IsEnabled.Should().BeTrue();
            stage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, 0, staged, 2);
            await WaitUntilAsync(() => !progress.IsVisible);

            updates.Where(update => update.Maximum == 4).Select(update => update.Value).Distinct()
                .Should().ContainInOrder(0d, 1d, 2d, 4d);
            updates.Should().OnlyContain(update => update.OnUIThread);
            progress.Maximum.Should().Be(4);
            progress.Value.Should().Be(4);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Stage_button_should_complete_after_an_index_lock_failure_and_allow_retry(bool showErrors)
    {
        AppSettings.ShowErrorsWhenStagingFiles.Value = showErrors;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        string lockPath = Path.Combine(_workingDirectory, ".git", "index.lock");
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            unstaged.SelectAll();
            Button stage = form.FindControl<Button>("toolStageItem")!;
            ProgressBar progress = form.FindControl<ProgressBar>("toolStripProgressBar1")!;
            FormStatus? error = null;
            string? output = null;
            double? progressWhileModal = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            using IDisposable closeError = DispatcherTimer.Run(() =>
            {
                if (form.OwnedWindows.OfType<FormStatus>().FirstOrDefault() is not { IsVisible: true } status)
                {
                    return true;
                }

                error = status;
                progressWhileModal = progress.IsVisible ? progress.Value : null;
                output = status.GetVisualDescendants().OfType<TextEditor>()
                    .FirstOrDefault(editor => editor.Name == "ConsoleOutput")?.Text;
                if (output?.Contains("index.lock", StringComparison.Ordinal) == true)
                {
                    status.FindControl<Button>("Ok")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                else if (DateTime.UtcNow >= deadline)
                {
                    status.Close();
                }

                return true;
            }, TimeSpan.FromMilliseconds(20));

            File.WriteAllText(lockPath, string.Empty);
            stage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            while ((progress.IsVisible || !stage.IsEnabled) && DateTime.UtcNow < deadline.AddSeconds(5))
            {
                await Task.Delay(10);
            }

            progress.IsVisible.Should().BeFalse();
            stage.IsEnabled.Should().BeTrue();

            if (showErrors)
            {
                error.Should().NotBeNull();
                progressWhileModal.Should().Be(2);
                output.Should().Contain("Stage 2 files").And.Contain("index.lock");
            }
            else
            {
                error.Should().BeNull();
            }

            await WaitForCountsAsync(unstaged, 2, staged, 0);
            module.GitExecutable.GetOutput(new GitArgumentBuilder("diff") { "--cached", "--name-only" }).Should().BeEmpty();
            double progressAfterFailure = progress.Value;
            double maximumAfterFailure = progress.Maximum;

            File.Delete(lockPath);
            unstaged.SelectAll();
            stage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, 0, staged, 2);

            maximumAfterFailure.Should().Be(4);
            progressAfterFailure.Should().Be(maximumAfterFailure);
        }
        finally
        {
            File.Delete(lockPath);
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task Stage_commands_should_focus_the_source_destination_after_reload(bool stageAll, bool filtered)
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            EditNetSpell message = form.GetTestAccessor().Message;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            ClickFileRow(form, unstaged);
            if (filtered)
            {
                unstaged.SetFilter("^tracked");
                unstaged.GitItemFilteredStatuses.Select(item => item.Name).Should().Equal("tracked.txt");
            }
            else if (!stageAll)
            {
                unstaged.SelectAll();
            }

            Button stage = form.FindControl<Button>(stageAll ? "toolStageAllItem" : "toolStageItem")!;
            stage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, filtered ? 1 : 0, staged, filtered ? 1 : 2);

            unstaged.IsFilterActive.Should().BeFalse();
            if (filtered)
            {
                staged.IsKeyboardFocusWithin.Should().BeTrue("Stage All with files still unstaged focuses the Staged list");
                staged.GitItemStatuses.Select(item => item.Name).Should().Equal("tracked.txt");
            }
            else
            {
                message.IsKeyboardFocusWithin.Should().BeTrue("the Commit message gets focus when staging empties Unstaged");
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_progress_bar_should_follow_the_adjacent_runtime_status_height()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2,
                form.FindControl<FileStatusList>("Staged")!, 0);
            ProgressBar progress = form.FindControl<ProgressBar>("toolStripProgressBar1")!;
            TextBlock counter = form.FindControl<TextBlock>("commitStagedCount")!;

            progress.Height.Should().Be(counter.Height - progress.Margin.Top - progress.Margin.Bottom);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_add_body_only_word_wrap_to_the_message_context_menu()
    {
        int originalLineLimit = AppSettings.CommitValidationMaxCntCharsPerLine;
        AppSettings.CommitValidationMaxCntCharsPerLine.Value = 12;
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        try
        {
            EditNetSpell message = form.GetTestAccessor().Message;
            message.Text = "subject line remains unchanged\nbody words need wrapping";

            EditNetSpellTestSupport.Accessor messageAccessor = message.GetSpellTestAccessor();
            messageAccessor.OpenContextMenu();
            MenuItem wordWrap = messageAccessor.ContextMenu.Items
                .OfType<MenuItem>()
                .Single(item => Equals(item.Header, "_Word wrap (except subject line)"));

            wordWrap.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            message.Text.Split('\n')[0].Should().Be("subject line remains unchanged");
            message.Text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Should().Be("subject line remains unchanged\nbody words\nneed\nwrapping");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
            AppSettings.CommitValidationMaxCntCharsPerLine.Value = originalLineLimit;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_match_the_96_dpi_designer_shell_and_control_order()
    {
        using DialogThemeProbe palette = new();
        AppSettings.ThemeId = ThemeId.DefaultLight;
        AvaloniaThemeSettings.ApplyAppSettings();
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithStagedAndUnstagedChanges()));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 1);

            form.ClientSize.Should().Be(new Size(918, 644));
            Grid splitMain = form.FindControl<Grid>("splitMain")!;
            Grid splitLeft = form.FindControl<Grid>("splitLeft")!;
            Grid splitRight = form.FindControl<Grid>("splitRight")!;
            Grid tableLayoutPanel1 = form.FindControl<Grid>("tableLayoutPanel1")!;
            NativeToolStrip toolbarCommit = form.FindControl<NativeToolStrip>("toolbarCommit")!;
            StackPanel flowCommitButtons = form.FindControl<StackPanel>("flowCommitButtons")!;
            Grid toolStripContainer = form.FindControl<Grid>("toolStripContainer1")!;
            Grid topToolStripPanel = form.FindControl<Grid>("_topPanel")!;
            Grid contentPanel = form.FindControl<Grid>("_contentPanel")!;

            splitMain.ColumnDefinitions.Select(column => column.Width).Should().Equal(
                new GridLength(397),
                new GridLength(6),
                new GridLength(1, GridUnitType.Star));
            splitLeft.RowDefinitions.Select(row => row.Height).Should().Equal(
                new GridLength(268),
                new GridLength(6),
                new GridLength(1, GridUnitType.Star));
            splitRight.RowDefinitions.Select(row => row.Height).Should().Equal(
                new GridLength(1, GridUnitType.Star),
                new GridLength(6),
                new GridLength(192));
            splitRight.RowDefinitions.Select(row => row.ActualHeight).Should().Equal(412, 6, 192);
            tableLayoutPanel1.RowDefinitions.Select(row => row.Height).Should().Equal(
                new GridLength(28),
                new GridLength(1, GridUnitType.Star));
            splitLeft.Bounds.Size.Should().Be(new Size(391, 610));
            splitRight.Bounds.Size.Should().Be(new Size(509, 610));
            foreach (Grid split in new[] { splitLeft, splitRight })
            {
                foreach (int row in new[] { 0, 2 })
                {
                    Border frame = split.Children.OfType<Border>().Single(border => Grid.GetRow(border) == row);
                    Grid panel = split.Children.OfType<Grid>().Single(grid => Grid.GetRow(grid) == row);
                    frame.IsHitTestVisible.Should().BeFalse();
                    frame.BorderThickness.Should().Be(new Thickness(1));
                    frame.BorderBrush.Should().BeSameAs(AvaloniaThemeResources.GetThemeBrush("GitExtensionsSectionBorderBrush"));
                    panel.Bounds.Should().Be(frame.Bounds.Deflate(frame.BorderThickness));
                }
            }

            form.Background.Should().BeSameAs(AvaloniaThemeResources.GetThemeBrush("GitExtensionsOtherBackgroundBrush"));
            foreach (Grid split in new[] { splitMain, splitLeft, splitRight })
            {
                GridSplitter splitter = split.Children.OfType<GridSplitter>().Single();
                splitter.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.A.Should().Be(0);
            }

            Border status = form.FindControl<Border>("commitStatusStrip")!;
            status.BorderBrush.Should().BeSameAs(AvaloniaThemeResources.GetThemeBrush("GitExtensionsStatusStripTopBrush"));
            status.Background.Should().BeSameAs(AvaloniaThemeResources.GetThemeBrush("GitExtensionsKnownColorControlBrush"));
            NativeStatusStripSizingGrip grip = status.GetVisualDescendants().OfType<NativeStatusStripSizingGrip>().Single();
            TextBlock cursorColumn = form.FindControl<TextBlock>("commitCursorColumn")!;
            cursorColumn.Bounds.Width.Should().Be(40);
            cursorColumn.Bounds.Right.Should().BeLessThanOrEqualTo(grip.Bounds.Left);
            grip.TranslatePoint(new Point(grip.Bounds.Width, grip.Bounds.Height), status)!.Value
                .Should().Be(new Point(status.Bounds.Width, status.Bounds.Height));
            form.InputHitTest(status.TranslatePoint(new Point(status.Bounds.Width - 6, status.Bounds.Height - 10), form)!.Value)
                .Should().BeSameAs(grip);
            Image branchIcon = form.FindControl<Image>("toolStripStatusBranchIcon")!;
            Border branchSlot = branchIcon.GetVisualParent().Should().BeOfType<Border>().Which;
            branchSlot.Bounds.Size.Should().Be(new Size(17, 17));
            branchIcon.Bounds.Size.Should().Be(new Size(16, 16));
            branchIcon.Bounds.Right.Should().Be(branchSlot.Bounds.Width);
            branchIcon.VerticalAlignment.Should().Be(Avalonia.Layout.VerticalAlignment.Center);
            Avalonia.Media.RenderOptions.GetBitmapInterpolationMode(branchIcon).Should().Be(Avalonia.Media.Imaging.BitmapInterpolationMode.None);
            tableLayoutPanel1.Background.Should().BeSameAs(status.Background);
            foreach (FileStatusList list in new[] { unstaged, staged })
            {
                list.FindControl<StackPanel>("Toolbar")!.Background.Should().BeAssignableTo<Avalonia.Media.ILinearGradientBrush>();
            }

            flowCommitButtons.Bounds.Width.Should().Be(171);
            toolbarCommit.Bounds.Width.Should().Be(324);
            topToolStripPanel.GetVisualAncestors().Should().Contain(toolStripContainer);
            contentPanel.GetVisualAncestors().Should().Contain(toolStripContainer);
            form.FindControl<NativeToolStrip>("toolbarSelectionFilter")!.GetVisualAncestors().Should().Contain(topToolStripPanel);
            unstaged.GetVisualAncestors().Should().Contain(contentPanel);

            Grid toolbarStaged = form.FindControl<Grid>("toolbarStaged")!;
            toolbarStaged.ColumnDefinitions.Select(column => column.Width).Should().Equal(
                new GridLength(2),
                new GridLength(23),
                new GridLength(6),
                GridLength.Auto,
                new GridLength(1, GridUnitType.Star),
                GridLength.Auto,
                new GridLength(6),
                new GridLength(23),
                new GridLength(2));
            foreach ((string name, double width) in new[] { ("toolUnstageItem", 70d), ("toolStageItem", 56d) })
            {
                Button item = form.FindControl<Button>(name)!;
                item.MinWidth.Should().Be(width);
                item.Bounds.Width.Should().Be(Math.Max(width, item.DesiredSize.Width));
            }

            Grid.GetColumn(form.FindControl<Button>("toolUnstageAllItem")!).Should().Be(1);
            Grid.GetColumn(form.FindControl<Button>("toolUnstageItem")!).Should().Be(3);
            Grid.GetColumn(form.FindControl<Button>("toolStageItem")!).Should().Be(5);
            Grid.GetColumn(form.FindControl<Button>("toolStageAllItem")!).Should().Be(7);
            foreach (string name in new[] { "toolUnstageAllItem", "toolUnstageItem", "toolStageItem", "toolStageAllItem" })
            {
                Button button = form.FindControl<Button>(name)!;
                (button.Background as Avalonia.Media.ISolidColorBrush)?.Color.A.Should().Be(0,
                    "the source stage and unstage commands are flat ToolStrip items");
            }

            Grid.GetColumn(flowCommitButtons).Should().Be(0);
            Grid.GetRowSpan(flowCommitButtons).Should().Be(2);
            form.FindControl<FileViewer>("SelectedDiff")!.TranslatePoint(default, splitRight)!.Value.Y
                .Should().BeLessThan(form.FindControl<GitUI.SpellChecker.EditNetSpell>("Message")!.TranslatePoint(default, splitRight)!.Value.Y);

            DropDownButton messageMenu = form.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!;
            DropDownButton optionsMenu = form.FindControl<DropDownButton>("tsmiOptions")!;
            DropDownButton templatesMenu = form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!;
            toolbarCommit.Items.Should().Equal(messageMenu, optionsMenu, templatesMenu,
                form.FindControl<Button>("createBranchToolStripButton")!);
            NativeToolStrip.GetItemAlignTrailing(optionsMenu).Should().BeTrue();
            IconDropDownButton messageTool = messageMenu.Should().BeOfType<IconDropDownButton>().Which;
            messageTool.GetVisualDescendants().OfType<Image>().Should().Contain(image => image.Source == messageTool.Icon);
            optionsMenu.Should().BeOfType<IconDropDownButton>().Which.Icon.Should().BeNull();
            AssertMenuCaptionFits(messageMenu, "Commit message");
            AssertMenuCaptionFits(optionsMenu, "Options");
            templatesMenu.Parent.Should().BeSameAs(toolbarCommit);
            optionsMenu.Bounds.Width.Should().BeGreaterThan(0, "Options must remain visible before toolbar overflow items");

            static void AssertMenuCaptionFits(DropDownButton button, string expected)
            {
                TextBlock caption = button.GetVisualDescendants().OfType<TextBlock>()
                    .Single(text => text.Text?.Replace("_", string.Empty, StringComparison.Ordinal) == expected);
                TextBlock measured = new()
                {
                    Text = expected,
                    FontFamily = caption.FontFamily,
                    FontSize = caption.FontSize,
                    FontStyle = caption.FontStyle,
                    FontWeight = caption.FontWeight,
                    UseLayoutRounding = false,
                };
                measured.Measure(Size.Infinity);
                caption.Bounds.Width.Should().BeGreaterThanOrEqualTo(measured.DesiredSize.Width,
                    "the ToolStrip caption must fit before the dropdown arrow");
            }

            toolbarCommit.GetItemPlacement(templatesMenu).Should().Be(NativeToolStripItemPlacement.Overflow,
                "the source ToolStrip overflows templates at the 324-DIP Designer width");
            toolbarCommit.OverflowButton.IsVisible.Should().BeTrue();

            flowCommitButtons.GetVisualChildren().OfType<Control>().Select(control => control.Name).Should().ContainInOrder(
                "Commit",
                "CommitAndPush",
                "StageInSuperproject",
                "Amend",
                "AmendPanel",
                "StashStaged",
                "btnResetAllChanges",
                "btnResetUnstagedChanges");
            new[] { "Commit", "CommitAndPush", "StashStaged", "btnResetAllChanges", "btnResetUnstagedChanges" }
                .Select(name => form.FindControl<Button>(name)!.Width)
                .Should().OnlyContain(width => width == 171);
            Button reset = form.FindControl<Button>("btnResetUnstagedChanges")!;
            Image icon = reset.GetVisualDescendants().OfType<Image>().Single();
            AccessText caption = reset.GetVisualDescendants().OfType<AccessText>().Single();
            caption.Bounds.Left.Should().BeGreaterThan(icon.Bounds.Right);
            caption.Bounds.Right.Should().BeLessThanOrEqualTo(reset.Bounds.Width);
            form.FindControl<Button>("ResetSoft")!.Width.Should().Be(159);
            ToolTip.GetTip(form.FindControl<Button>("ResetSoft")!).Should().Be(
                "Perform a soft reset to the previous commit; leaves working directory and index untouched");
            ToolTip.GetTip(form.FindControl<CheckBox>("StageInSuperproject")!).Should().Be(
                "Stage current submodule in superproject after commit");
            form.FindControl<TextBlock>("commitStagedCount")!.Text.Should().Be("1/2");
            form.FindControl<Button>("Commit")!.IsEnabled.Should().BeTrue(
                "the original validates an empty commit message after the enabled Commit button is invoked");
            form.FindControl<Button>("toolStageItem")!.IsEnabled.Should().BeTrue();
            form.FindControl<Button>("toolUnstageItem")!.IsEnabled.Should().BeTrue();

            CaptureNode[] semanticNodes = Flatten(
                new AvaloniaControlTreeReader(form, renderScale: 1)
                    .ReadPrimary(form, new PixelSize(918, 644)).Root).ToArray();
            semanticNodes.Should().Contain(node => node.FieldName == "_topPanel" && node.Dock == "Top");
            semanticNodes.Should().Contain(node => node.FieldName == "_bottomPanel" && node.Dock == "Bottom");
            semanticNodes.Should().Contain(node => node.FieldName == "_leftPanel" && node.Dock == "Left");
            semanticNodes.Should().Contain(node => node.FieldName == "_rightPanel" && node.Dock == "Right");
            semanticNodes.Should().Contain(node => node.FieldName == "_contentPanel" && node.Dock == "Fill");
            semanticNodes.Should().NotContain(node => node.FieldName == null && node.ControlKind == "split");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_overflow_hit_target_inside_a_narrow_window()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithStagedAndUnstagedChanges()));
        try
        {
            form.Show();
            NativeToolStrip strip = form.FindControl<NativeToolStrip>("toolbarCommit")!;
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 1);

            form.Width = 720;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            strip.HasOverflow.Should().BeTrue();
            Button chevron = strip.OverflowButton;
            Point click = chevron.TranslatePoint(new Rect(chevron.Bounds.Size).Center, form)
                ?? throw new InvalidOperationException("The overflow chevron must be attached to Commit.");
            new Rect(form.ClientSize).Contains(click).Should().BeTrue();
            form.MouseDown(click, MouseButton.Left);
            form.MouseUp(click, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            strip.IsOverflowOpen.Should().BeTrue();
            strip.OverflowItems.Should().Contain(item => item.Name == "commitMessageToolStripMenuItem");

            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();

            strip.IsOverflowOpen.Should().BeFalse();
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_unstaged_list_current_and_focus_amend_for_a_clean_repository()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateCleanRepository()));
        FormCommit.TestAccessor accessor = form.GetTestAccessor();
        try
        {
            form.Show();
            await WaitUntilAsync(() => accessor.Amend.IsFocused);

            form.GetCurrentFilesList().Should().BeSameAs(accessor.UnstagedList);
            accessor.Message.IsFocused.Should().BeFalse();

            using (AvaloniaControlStateDriver.Apply(
                       form,
                       new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal }))
            {
                accessor.Amend.IsFocused.Should().BeTrue();
                form.GetCurrentFilesList().Should().BeSameAs(accessor.UnstagedList);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(Key.D1, PhysicalKey.Digit1)]
    [TestCase(Key.D2, PhysicalKey.Digit2)]
    [TestCase(Key.D3, PhysicalKey.Digit3)]
    [TestCase(Key.D4, PhysicalKey.Digit4)]
    public async Task FormCommit_should_focus_the_original_pane_for_each_default_shortcut(Key key, PhysicalKey physical)
    {
        AppSettings.SerializedHotkeys.Value.Should().BeNullOrEmpty();
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithStagedAndUnstagedChanges()));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            TextEditor diff = form.FindControl<FileViewer>("SelectedDiff")!.TextEditor;
            await WaitForCountsAsync(unstaged, 1, staged, 1);
            await WaitUntilAsync(() => diff.Text.Contains("unstaged line", StringComparison.Ordinal));
            TextBox message = form.GetTestAccessor().Message.GetVisualDescendants().OfType<TextBox>().Single();
            Control source = key == Key.D4 ? diff.TextArea : message;
            source.Focus().Should().BeTrue();
            form.FocusManager!.GetFocusedElement().Should().BeSameAs(source);

            form.PressKey(key, physical, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();

            Control target = key switch
            {
                Key.D1 => unstaged,
                Key.D2 => diff.TextArea,
                Key.D3 => staged,
                Key.D4 => message,
                _ => throw new ArgumentOutOfRangeException(nameof(key)),
            };
            if (target is FileStatusList)
            {
                target.IsKeyboardFocusWithin.Should().BeTrue();
                form.GetCurrentFilesList().Should().BeSameAs(target);
            }
            else
            {
                form.FocusManager!.GetFocusedElement().Should().BeSameAs(target);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(RawInputModifiers.Control, "feat: ", 6)]
    [TestCase(RawInputModifiers.Control | RawInputModifiers.Shift, "feat(): ", 5)]
    public async Task ConventionalCommit_shortcut_should_select_feat_and_insert_the_prefix_on_Enter(
        RawInputModifiers modifiers, string expected, int caret)
    {
        AppSettings.UseFormCommitMessage.Value = true;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        using FormCommit form = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 820 };
        try
        {
            form.Show();
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
            form.UpdateLayout();
            EditNetSpell message = form.GetTestAccessor().Message;
            TextBox input = message.GetVisualDescendants().OfType<TextBox>().Single();
            MenuFlyout templates = (MenuFlyout)form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!.Flyout!;
            message.Text = string.Empty;
            form.ClickControl(input);
            input.IsFocused.Should().BeTrue();

            double widthAtOpen = 0;
            templates.Opening += (_, _) =>
            {
                foreach (MenuItem parent in templates.Items.OfType<MenuItem>())
                {
                    parent.AddHandler(MenuItem.SubmenuOpenedEvent, (_, _) => widthAtOpen = parent.Bounds.Width);
                }
            };

            form.PressKey(Key.T, PhysicalKey.T, modifiers);
            await WaitUntilAsync(() => templates.IsOpen, () => "the shortcut should open Templates");
            MenuItem conventional = templates.Items.OfType<MenuItem>().Single(parent =>
                parent.Items.OfType<MenuItem>().Any(item => Equals(item.Header, FeatCommitTypeForTest)));
            MenuItem feat = conventional.Items.OfType<MenuItem>().Single(item => Equals(item.Header, FeatCommitTypeForTest));
            await WaitUntilAsync(() => conventional.IsSubMenuOpen && feat.IsAttachedToVisualTree() && feat.Bounds.Width > 0,
                () => "the shortcut should open Conventional Commits and display its feat row");
            conventional.GetVisualAncestors().OfType<MenuFlyoutPresenter>().Single().SelectedItem.Should().BeSameAs(conventional);
            conventional.SelectedItem.Should().BeSameAs(feat);
            feat.IsSelected.Should().BeTrue();
            feat.IsEffectivelyVisible.Should().BeTrue();
            TopLevel popup = TopLevel.GetTopLevel(feat)!;
            popup.FocusManager!.GetFocusedElement().Should().BeSameAs(feat);
            widthAtOpen.Should().BePositive().And.Be(conventional.Bounds.Width, "the submenu must anchor to the final width of its parent row");
            message.Text.Should().BeEmpty();
            WinFormsToolStripMenuSizer.GetShortcutDisplayString(feat).Should().Be("Ctrl+T, Ctrl+Shift+T");
            conventional.Items.OfType<MenuItem>().Last().Icon.Should().BeOfType<Image>().Which.Source.Should().Be(GitUI.Properties.Images.Information);

            int clicks = 0;
            feat.Click += (_, _) => clicks++;
            popup.PressKey(Key.Enter, PhysicalKey.Enter);
            await WaitUntilAsync(() => !templates.IsOpen && !conventional.IsSubMenuOpen && input.IsFocused,
                () => "Enter should close both menus and return keyboard focus to the message editor");
            clicks.Should().Be(1);
            message.Text.Should().Be(expected);
            input.CaretIndex.Should().Be(caret);
            message.SelectionStart.Should().Be(caret);
            message.SelectionLength.Should().Be(0);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(null, "C")]
    [TestCase(WinFormsShims.Keys.F7, "F7")]
    [TestCase(WinFormsShims.Keys.None, null)]
    public void FormCommit_should_show_the_add_selection_shortcut_on_the_diff_menu(WinFormsShims.Keys? key, string? expected)
    {
        if (key is WinFormsShims.Keys configured)
        {
            _serviceContainer.GetRequiredService<IHotkeySettingsManager>().SaveSettings([new HotkeySettings(
                FormCommit.HotkeySettingsName,
                new HotkeyCommand((int)FormCommit.Command.AddSelectionToCommitMessage, nameof(FormCommit.Command.AddSelectionToCommitMessage)) { KeyData = configured })]);
        }

        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateCleanRepository()));
        FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
        MenuItem action = viewer.FindControl<ContextMenu>("contextMenu")!.Items.OfType<MenuItem>().Last();
        action.Header.Should().Be("Add selection to commit message");
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(action).Should().Be(expected);
    }

    [AvaloniaTest]
    [TestCase(WinFormsShims.Keys.F7, WinFormsShims.Keys.None, "F7")]
    [TestCase(WinFormsShims.Keys.None, WinFormsShims.Keys.F8, "F8")]
    [TestCase(WinFormsShims.Keys.None, WinFormsShims.Keys.None, null)]
    public void ConventionalCommit_shortcut_column_should_only_list_assigned_keys(WinFormsShims.Keys prefix, WinFormsShims.Keys scope, string? expected)
    {
        IHotkeySettingsManager hotkeys = _serviceContainer.GetRequiredService<IHotkeySettingsManager>();
        hotkeys.SaveSettings([new HotkeySettings(
            FormCommit.HotkeySettingsName,
            new HotkeyCommand((int)FormCommit.Command.ConventionalCommit_PrefixMessage, nameof(FormCommit.Command.ConventionalCommit_PrefixMessage)) { KeyData = prefix },
            new HotkeyCommand((int)FormCommit.Command.ConventionalCommit_PrefixMessageWithScope, nameof(FormCommit.Command.ConventionalCommit_PrefixMessageWithScope)) { KeyData = scope })]);

        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateCleanRepository()));
        form.PopulateCommitTemplates();
        MenuFlyout templates = (MenuFlyout)form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!.Flyout!;
        MenuItem feat = templates.Items.OfType<MenuItem>().SelectMany(parent => parent.Items.OfType<MenuItem>())
            .Single(item => Equals(item.Header, FeatCommitTypeForTest));
        WinFormsToolStripMenuSizer.GetShortcutDisplayString(feat).Should().Be(expected);
    }

    [AvaloniaTest]
    public async Task FormCommit_should_apply_the_original_conventional_commit_prefix_rules()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        FormCommit.TestAccessor accessor = form.GetTestAccessor();
        (string Current, int Position, bool Scope, string Expected, int ExpectedPosition)[] cases =
        [
            ("message", 0, false, "fix: message", 5),
            ("feat: message", 7, false, "fix: message", 6),
            ("feat(scope): message", 10, false, "fix(scope): message", 9),
            ("feat: message", 7, true, "fix(): message", 4),
            ("feat(scope): message", 10, true, "fix(scope): message", 12),
        ];

        try
        {
            form.Show();
            await WaitForCountsAsync(
                form.FindControl<FileStatusList>("Unstaged")!,
                2,
                form.FindControl<FileStatusList>("Staged")!,
                0);
            foreach ((string current, int position, bool scope, string expected, int expectedPosition) in cases)
            {
                accessor.SetMessageState(current, position);
                accessor.IncludeFeatureParentheses = scope;
                (string message, int selectionStart) = accessor.PrefixOrReplaceKeyword("fix");
                message.Should().Be(expected);
                selectionStart.Should().Be(expectedPosition);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_register_the_original_commit_message_auto_complete_providers()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));

        form.GetTestAccessor().Message.GetSpellTestAccessor().AutoCompleteProviderCount.Should().Be(2);

        form.Close();
    }

    [AvaloniaTest]
    public Task FormCommit_should_initialize_a_fixup_message_like_the_original()
        => AssertCommitKindAsync(CommitKind.Fixup, "fixup! Target commit", editable: false);

    [AvaloniaTest]
    public Task FormCommit_should_initialize_a_squash_message_like_the_original()
        => AssertCommitKindAsync(CommitKind.Squash, "squash! Target commit", editable: false);

    [AvaloniaTest]
    public Task FormCommit_should_initialize_an_amend_message_like_the_original()
        => AssertCommitKindAsync(
            CommitKind.Amend,
            $"amend! Target commit{Environment.NewLine}{Environment.NewLine}Target body",
            editable: true);

    [AvaloniaTest]
    [TestCase(true, null)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task FormCommit_should_keep_Amend_changes_made_during_draft_recovery(bool saved, bool? selected)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.UseFormCommitMessage.Value = true;
        GitModule module = CreateCleanRepository();
        using FormCommit form = new(new GitUICommands(_serviceContainer, module));
        FormCommit.TestAccessor controls = form.GetTestAccessor();
        TaskCompletionSource requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<bool> restored = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ICommitMessageManager manager = Substitute.For<ICommitMessageManager>();
        manager.GetMergeOrCommitMessageAsync(Arg.Any<CancellationToken>()).Returns("Saved draft");
        manager.GetAmendStateAsync(Arg.Do<CancellationToken>(_ => requested.TrySetResult())).Returns(restored.Task);
        typeof(FormCommit).GetField("_commitMessageManager", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(form, manager);
        FieldInfo lifecycleField = typeof(FormCommit).GetField("_lifecycleTasks", BindingFlags.Instance | BindingFlags.NonPublic)!;

        form.Show();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await requested.Task.WaitAsync(deadline.Token);
            if (selected is bool value)
            {
                controls.Message.Text = "Current draft";
                controls.Amend.IsChecked = !value;
                controls.Amend.IsChecked = value;
            }

            restored.TrySetResult(saved);
            IEnumerable<Task> lifecycleTasks = (IEnumerable<Task>)lifecycleField.GetValue(form)!;
            await Task.WhenAll(lifecycleTasks).WaitAsync(deadline.Token);

            controls.Amend.IsChecked.Should().Be(selected ?? saved);
            controls.Message.Text.Should().Be(selected is null ? "Saved draft" : "Current draft");
        }
        finally
        {
            restored.TrySetResult(saved);
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_load_the_git_template_instead_of_the_recovery_message_when_the_editor_is_disabled()
    {
        bool useFormCommitMessage = AppSettings.UseFormCommitMessage;
        AppSettings.UseFormCommitMessage.Value = false;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        string templatePath = Path.Combine(_workingDirectory, "commit-template.txt");
        File.WriteAllText(templatePath, "Configured template");
        module.SetSetting("commit.template", templatePath);
        File.WriteAllText(Path.Combine(module.WorkingDirGitDir, "COMMIT_EDITMSG"), "Recovered message");

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.GetTestAccessor().Message.Text == "Configured template");

            form.GetTestAccessor().Message.Text.Should().Be("Configured template");
            form.GetTestAccessor().Message.IsEnabled.Should().BeFalse();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
            AppSettings.UseFormCommitMessage.Value = useFormCommitMessage;
        }
    }

    private async Task AssertCommitKindAsync(CommitKind kind, string expected, bool editable)
    {
        string gitDirectory = Path.Combine(_workingDirectory, ".git");
        Directory.CreateDirectory(gitDirectory);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.WorkingDirGitDir.Returns(gitDirectory);
        module.CommitEncoding.Returns(Encoding.UTF8);
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetSelectedBranch().Returns("main");
        module.GetAllChangedFilesWithSubmodulesStatus(Arg.Any<CancellationToken>()).Returns([]);
        module.GetRefs(Arg.Any<RefsFilter>()).Returns([]);
        module.GetRemoteNames().Returns([]);
        GitUICommands commands = new(_serviceContainer, module);
        GitRevision revision = new(ObjectId.Parse("0123456789012345678901234567890123456789"))
        {
            Subject = "Target commit",
            Body = "Target body",
        };

        FormCommit form = new(commands, kind, revision);
        try
        {
            form.Show();
            GitUI.SpellChecker.EditNetSpell message = form.GetTestAccessor().Message;
            Button modifyMessage = form.FindControl<Button>("modifyCommitMessageButton")
                ?? throw new InvalidOperationException("Modify-message button was not created.");

            Stopwatch stopwatch = Stopwatch.StartNew();
            while (string.IsNullOrEmpty(message.Text) && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }

            message.Text.Should().NotBeNullOrEmpty($"the {kind} initial message should be assigned");
            message.Text!.Replace("\r\n", "\n", StringComparison.Ordinal).Should().Be(
                expected.Replace("\r\n", "\n", StringComparison.Ordinal),
                $"the {kind} mode should preserve the original autosquash message format");
            message.IsEnabled.Should().Be(editable);
            modifyMessage.IsVisible.Should().Be(!editable);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_signing_combo_should_keep_focus_after_picking_an_item()
    {
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        form.Show();
        try
        {
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
            DropDownButton options = form.FindControl<DropDownButton>("tsmiOptions")!;
            Flyout flyout = (Flyout)options.Flyout!;
            ComboBox signing = form.FindControl<ComboBox>("gpgSignCommitToolStripComboBox")!;
            Click(options);
            await WaitUntilAsync(() => flyout.IsOpen && signing.Bounds.Height > 0);
            Click(signing);
            await WaitUntilAsync(() => signing.IsDropDownOpen && signing.ContainerFromIndex(1) is { Bounds.Height: > 0 });
            Click(signing.ContainerFromIndex(1)!);
            await WaitUntilAsync(() => !signing.IsDropDownOpen);
            Dispatcher.UIThread.RunJobs();
            flyout.IsOpen.Should().BeTrue();
            signing.SelectedIndex.Should().Be(1);
            signing.IsFocused.Should().BeTrue();
            TextBox author = form.FindControl<TextBox>("toolAuthor")!;
            Click(author);
            author.IsFocused.Should().BeTrue();
            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            signing.IsFocused.Should().BeFalse();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }

        static void Click(Control control)
        {
            TopLevel root = TopLevel.GetTopLevel(control)!;
            Point point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseMove(point);
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_signing_combo_should_paint_the_popup_renderer_and_focused_selection([Values] bool dark)
    {
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()))
        {
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        form.Show();
        try
        {
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
            DropDownButton options = form.FindControl<DropDownButton>("tsmiOptions")!;
            Flyout flyout = (Flyout)options.Flyout!;
            ComboBox signing = form.FindControl<ComboBox>("gpgSignCommitToolStripComboBox")!;
            TextBox author = form.FindControl<TextBox>("toolAuthor")!;
            flyout.ShowAt(options);
            await WaitUntilAsync(() => flyout.IsOpen && signing.Bounds.Height > 0);
            TopLevel popup = TopLevel.GetTopLevel(signing) ?? throw new AssertionException("The signing selector must be attached.");
            Border face = signing.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
            Border arrow = signing.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "DropDownOverlay");
            ContentControl caption = signing.GetVisualDescendants().OfType<ContentControl>().Single(part => part.Name == "ContentPresenter");
            signing.SelectedIndex = 1;
            author.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            popup.UpdateLayout();
            Point park = author.TranslatePoint(new Point(8, 8), popup)!.Value;
            popup.MouseMove(park);
            CheckState(false, false);
            popup.MouseMove(signing.TranslatePoint(new Point(40, 10), popup)!.Value);
            CheckState(true, false);
            popup.MouseMove(signing.TranslatePoint(new Point(signing.Bounds.Width - 8, 10), popup)!.Value);
            CheckState(true, false);
            signing.Focus(NavigationMethod.Pointer).Should().BeTrue();
            CheckState(true, true);
            popup.MouseMove(park);
            CheckState(false, true);
            author.Focus().Should().BeTrue();
            CheckState(false, false);
            signing.SelectedIndex.Should().Be(1);
            signing.IsDropDownOpen.Should().BeFalse();
            form.FindControl<TextBox>("toolStripGpgKeyTextBox")!.IsVisible.Should().BeFalse();
            flyout.Hide();

            void CheckState(bool hovered, bool focused)
            {
                Dispatcher.UIThread.RunJobs();
                popup.UpdateLayout();
                signing.IsPointerOver.Should().Be(hovered);
                signing.IsKeyboardFocusWithin.Should().Be(focused);
                bool hot = hovered || focused;
                string rim = hot ? dark ? "#2864B4" : "#A0A0A0" : dark ? "#323232" : "#FFFFFF";
                double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(signing);
                face.BorderThickness.Should().Be(new Thickness(pixel));
                arrow.BorderThickness.Should().Be(new Thickness(pixel, 0, 0, 0));
                arrow.Margin.Should().Be(new Thickness(0, pixel, pixel, pixel));
                AssertColor(face.BorderBrush, rim);
                AssertColor(face.Background, dark ? "#202020" : "#F0F0F0");
                arrow.IsVisible.Should().BeTrue();
                if (dark && !hot)
                {
                    arrow.Background.Should().BeAssignableTo<Avalonia.Media.ILinearGradientBrush>();
                }
                else
                {
                    AssertColor(arrow.Background, dark ? "#2F4159" : "#F0F0F0");
                }

                if (focused)
                {
                    AssertColor(caption.Background, "#0078D7");
                    AssertColor(caption.Foreground, "#FFFFFF");
                }
                else
                {
                    caption.Background.Should().BeNull();
                }
            }

            static void AssertColor(Avalonia.Media.IBrush? brush, string expected)
                => brush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.Should().Be(Avalonia.Media.Color.Parse(expected));
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_options_should_fit_the_framed_author_and_GPG_key()
    {
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        form.Show();
        try
        {
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
            DropDownButton options = form.FindControl<DropDownButton>("tsmiOptions")!;
            Flyout flyout = (Flyout)options.Flyout!;
            Border body = (Border)flyout.Content!;
            TextBox author = form.FindControl<TextBox>("toolAuthor")!;
            TextBox key = form.FindControl<TextBox>("toolStripGpgKeyTextBox")!;
            ComboBox signing = form.FindControl<ComboBox>("gpgSignCommitToolStripComboBox")!;
            signing.SelectedIndex = 0;
            flyout.ShowAt(options);
            await WaitUntilAsync(() => flyout.IsOpen && body.Bounds.Height > 0);
            double collapsedHeight = body.Bounds.Height;
            key.IsVisible.Should().BeFalse();
            signing.Classes.Should().Contain("gitextensions-popup-combo");
            signing.Classes.Should().Contain("gitextensions-toolbar-input");

            signing.SelectedIndex = 3;
            await WaitUntilAsync(() => key.Bounds.Height > 0);
            body.Bounds.Height.Should().BeGreaterThan(collapsedHeight);
            key.TranslatePoint(new Point(0, key.Bounds.Height), body)!.Value.Y.Should()
                .BeLessThanOrEqualTo(body.Bounds.Height - body.BorderThickness.Bottom - 2);
            foreach (TextBox input in new[] { author, key })
            {
                input.Should().BeOfType<NativeToolStripTextBox>();
                (input.Bounds.Width * WinFormsTextMeasurer.GetRenderScaling(input)).Should().BeApproximately(230, 0.01);
                input.TranslatePoint(new Point(0, input.Bounds.Height), body)!.Value.Y.Should()
                    .BeLessThanOrEqualTo(body.Bounds.Height - body.BorderThickness.Bottom);
                Border frame = input.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NativeFrame");
                frame.BorderThickness.Should().Be(new Thickness(1 / WinFormsTextMeasurer.GetRenderScaling(input)));
                frame.BorderBrush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.Should().Be(AvaloniaThemeResources.ToMediaColor(
                    AvaloniaThemeResources.ResolveNativeSystemColor(false, System.Drawing.KnownColor.WindowFrame)));
                input.Focus().Should().BeTrue();
                frame.BorderBrush.Should().BeSameAs(AvaloniaThemeResources.GetThemeBrush("GitExtensionsNativeFixedSingleBorderBrush"));
                input.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NativeUnderline").IsVisible.Should().BeFalse();
            }

            signing.SelectedIndex = 0;
            await WaitUntilAsync(() => body.Bounds.Height == collapsedHeight);
            key.IsVisible.Should().BeFalse();
            flyout.Hide();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_build_the_complete_commit_argument_contract()
    {
        bool useFormCommitMessage = AppSettings.UseFormCommitMessage;
        AppSettings.UseFormCommitMessage.Value = true;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.FindControl<ToolStripMenuItem>("signOffToolStripMenuItem")!.IsChecked = true;
            form.FindControl<ToolStripMenuItem>("noVerifyToolStripMenuItem")!.IsChecked = true;
            form.FindControl<CheckBox>("ResetAuthor")!.IsChecked = true;
            form.FindControl<TextBox>("toolAuthor")!.Text = "Custom Author <author@example.com>";
            form.FindControl<ComboBox>("gpgSignCommitToolStripComboBox")!.SelectedIndex = 3;
            form.FindControl<TextBox>("toolStripGpgKeyTextBox")!.Text = "ABC123";

            string arguments = form.CreateCommitArguments(amend: true, allowEmpty: true).ToString();

            arguments.Should().Contain("--amend");
            arguments.Should().Contain("--signoff");
            arguments.Should().Contain("--no-verify");
            arguments.Should().Contain("--author=\"Custom Author <author@example.com>\"");
            arguments.Should().Contain("--gpg-sign=ABC123");
            arguments.Should().Contain("--allow-empty");
            arguments.Should().Contain("--reset-author");
            arguments.Should().Contain("COMMITMESSAGE");
        }
        finally
        {
            AppSettings.UseFormCommitMessage.Value = useFormCommitMessage;
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_underline_only_the_hovered_status_link()
    {
        GitModule module = CreateCleanRepository();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            HyperlinkButton author = form.FindControl<HyperlinkButton>("commitAuthorStatus")!;
            HyperlinkButton remote = form.FindControl<HyperlinkButton>("remoteNameLabel")!;
            await WaitUntilAsync(() => author.Content is string { Length: > 0 } && remote.Content is string { Length: > 0 } name && name != "(Remote name)");
            form.UpdateLayout();
            form.MouseMove(new Point(1, 1), RawInputModifiers.None);
            AutomationProperties.GetHelpText(author).Should().Be("Click to change author information.");
            foreach (HyperlinkButton link in new[] { author, remote })
            {
                ControlAutomationPeer.CreatePeerForElement(link)!.GetName().Should().Be((string)link.Content!);
                TextBlock text = link.GetVisualDescendants().OfType<TextBlock>().Single();
                text.TextDecorations.Should().BeNullOrEmpty();
                Point point = text.TranslatePoint(new Point(text.Bounds.Width / 2, text.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.None);
                link.IsPointerOver.Should().BeTrue();
                text.TextDecorations.Should().ContainSingle().Which.Location.Should().Be(Avalonia.Media.TextDecorationLocation.Underline);
                ContentPresenter presenter = link.GetVisualDescendants().OfType<ContentPresenter>().Single(c => c.Name == "PART_ContentPresenter");
                presenter.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.A.Should().Be(0);
                form.MouseMove(new Point(1, 1), RawInputModifiers.None);
                text.TextDecorations.Should().BeNullOrEmpty();
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_existing_title_when_HEAD_becomes_detached()
    {
        GitModule module = CreateCleanRepository();
        GitUICommands commands = new(_serviceContainer, module);
        FormCommit form = new(commands);
        try
        {
            form.Show();
            TextBlock branch = form.FindControl<TextBlock>("branchNameLabel")!;
            HyperlinkButton remote = form.FindControl<HyperlinkButton>("remoteNameLabel")!;
            await WaitUntilAsync(() => branch.Text?.EndsWith("\u2192", StringComparison.Ordinal) == true);
            string? trackedTitle = form.Title;
            trackedTitle.Should().Contain(module.GetSelectedBranch());
            (remote.Content as string).Should().NotBeNullOrEmpty();

            commands.DoActionOnRepo(() =>
            {
                module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "--detach", "HEAD" });
                return true;
            }).Should().BeTrue();

            string detachedName = module.GetSelectedBranch();
            await WaitUntilAsync(() => branch.Text == detachedName && Equals(remote.Content, string.Empty));
            AutomationProperties.GetName(remote).Should().BeNullOrEmpty();
            form.Title.Should().Be(trackedTitle);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_refresh_the_remote_label_after_the_remotes_dialog()
    {
        GitModule module = CreateCleanRepository();
        string currentBranch = module.GetSelectedBranch();
        string remoteDirectory = Path.Combine(_workingDirectory, "remote");
        Directory.CreateDirectory(remoteDirectory);
        module.AddRemote("origin", remoteDirectory).Should().BeEmpty();
        GitUICommands commands = new(_serviceContainer, module);
        FormCommit form = new(commands);
        try
        {
            form.Show();
            HyperlinkButton remote = form.FindControl<HyperlinkButton>("remoteNameLabel")!;
            await WaitUntilAsync(() => (remote.Content as string)?.StartsWith($"origin/{currentBranch}", StringComparison.Ordinal) == true);
            AutomationPeer remotePeer = ControlAutomationPeer.CreatePeerForElement(remote)!;
            remotePeer.GetName().Should().Be((string)remote.Content!);

            string? preselectedBranch = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormRemotes dialog)
                {
                    dialog.Opened += (_, _) =>
                    {
                        preselectedBranch = dialog.PreselectLocalOnLoad;
                        module.SetSetting($"branch.{currentBranch}.remote", "origin");
                        module.SetSetting($"branch.{currentBranch}.merge", "refs/heads/integration");
                        Dispatcher.UIThread.Post(dialog.Close);
                    };
                }
            });

            commands.RepoChangedNotifier.Lock();
            try
            {
                form.UpdateLayout();
                Point point = remote.TranslatePoint(new Point(remote.Bounds.Width / 2, remote.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, RawInputModifiers.None);
                form.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Left, RawInputModifiers.None);

                await WaitUntilAsync(() => preselectedBranch is not null);
                preselectedBranch.Should().Be(currentBranch);
                await WaitUntilAsync(() => Equals(remote.Content, "origin/integration"),
                    () => "closing the remotes dialog refreshes the label while notification is deferred");
                remotePeer.GetName().Should().Be("origin/integration");
            }
            finally
            {
                commands.RepoChangedNotifier.UnLock(requestNotify: false);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_apply_the_original_message_from_the_history_flyout()
    {
        const string previous = "  Restored subject  \n\n  body \t  ";
        AppSettings.CommitDialogShowOnlyMyMessages.Value = false;
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateCleanRepository()));
        try
        {
            form.Show();
            AppSettings.LastCommitMessage.Value = previous;
            DropDownButton history = form.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!;
            form.UpdateLayout();
            Click(history);
            Dispatcher.UIThread.RunJobs();

            MenuFlyout flyout = (MenuFlyout)history.Flyout!;
            flyout.IsOpen.Should().BeTrue();
            MenuItem saved = flyout.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, previous));
            saved.GetVisualAncestors().OfType<NativeFilterToolStripDropDownPanel>().Should().ContainSingle();
            Click(saved);
            Dispatcher.UIThread.RunJobs();

            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            form.GetTestAccessor().Message.Text.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Should().Be("Restored subject  \n\n  body");
            flyout.Items.OfType<Control>().TakeLast(3).Select(item => item.Name).Should().Equal(
                "toolStripMenuItem1", "generateListOfChangesInSubmodulesChangesToolStripMenuItem", "ShowOnlyMyMessagesToolStripMenuItem");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }

        static void Click(Control target)
        {
            TopLevel root = TopLevel.GetTopLevel(target)
                ?? throw new InvalidOperationException("The visible item must belong to a top level.");
            Point point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), root)!.Value;
            root.MouseMove(point, RawInputModifiers.None);
            root.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            root.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
    }

    [AvaloniaTest]
    public async Task CommitTemplates_should_separate_registered_and_saved_templates()
    {
        const string registeredName = "Registered template for parity";
        const string savedName = "Saved template for parity";
        IGitModule module = CreateCleanRepository();
        CommitTemplateManager templates = new(() => module);
        templates.Register(registeredName, () => "Registered body", icon: null, isRegex: false);
        CommitTemplateItem.SaveToSettings([new CommitTemplateItem(savedName, "Saved body", icon: null, isRegex: false)]);
        FormCommit form = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 820 };
        try
        {
            form.Show();
            form.UpdateLayout();
            DropDownButton button = form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!;
            MenuFlyout flyout = (MenuFlyout)button.Flyout!;
            form.ClickControl(button);
            await WaitUntilAsync(() => flyout.IsOpen && flyout.Items.OfType<Separator>().FirstOrDefault()?.IsAttachedToVisualTree() == true);
            flyout.IsOpen.Should().BeTrue();
            object?[] items = [.. flyout.Items];
            int savedIndex = Array.FindIndex(items, item => item is MenuItem menu && Equals(menu.Header, savedName));
            savedIndex.Should().BeGreaterThanOrEqualTo(2);
            items[savedIndex - 1].Should().BeOfType<Separator>();
            items[savedIndex - 2].Should().BeOfType<MenuItem>().Which.Header.Should().Be(registeredName);
            items[savedIndex + 1].Should().BeOfType<Separator>();
            ((Separator)items[savedIndex - 1]!).GetVisualAncestors().OfType<NativeFilterToolStripDropDownPanel>().Should().ContainSingle();
        }
        finally
        {
            templates.Unregister(registeredName);
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_load_message_history_and_saved_templates()
    {
        string lastCommitMessage = AppSettings.LastCommitMessage;
        string commitTemplates = AppSettings.CommitTemplates;
        bool showOnlyMyMessages = AppSettings.CommitDialogShowOnlyMyMessages;
        string gitDirectory = Path.Combine(_workingDirectory, ".git");
        Directory.CreateDirectory(gitDirectory);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.WorkingDirGitDir.Returns(gitDirectory);
        module.CommitEncoding.Returns(Encoding.UTF8);
        module.FilesEncoding.Returns(Encoding.UTF8);
        module.GetSelectedBranch().Returns("main");
        module.GetAllChangedFilesWithSubmodulesStatus(Arg.Any<CancellationToken>()).Returns([]);
        module.GetRefs(Arg.Any<RefsFilter>()).Returns([]);
        module.GetRemoteNames().Returns([]);
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            AppSettings.LastCommitMessage.Value = "Last message from another repository";
            AppSettings.CommitDialogShowOnlyMyMessages.Value = false;
            CommitTemplateItem.SaveToSettings([new CommitTemplateItem("Saved template", "Template body", icon: null, isRegex: false)]);
            MenuFlyout messageHistory = (MenuFlyout)form.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!.Flyout!;
            MenuFlyout templates = (MenuFlyout)form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!.Flyout!;

            form.PopulateCommitMessageHistory();
            MenuItem lastMessage = messageHistory.Items
                .OfType<MenuItem>()
                .First(item => Equals(item.Header, "Last message from another repository"));
            lastMessage.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            form.GetTestAccessor().Message.Text.Should().Be("Last message from another repository");

            form.PopulateCommitTemplates();
            MenuItem savedTemplate = templates.Items
                .OfType<MenuItem>()
                .First(item => Equals(item.Header, "Saved template"));
            savedTemplate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            form.GetTestAccessor().Message.Text.Should().Be("Template body");

            MenuItem conventional = templates.Items.OfType<MenuItem>().Last(item => item.Items.OfType<MenuItem>().Any());
            conventional.Items.OfType<MenuItem>().Select(item => item.Header).Should().Contain(FeatCommitTypeForTest);

            // The commit-message settings entry follows the conventional-commits submenu.
            templates.Items.OfType<MenuItem>().Last().Header
                .Should().Be("_Edit commit message templates and settings...");
        }
        finally
        {
            AppSettings.LastCommitMessage.Value = lastCommitMessage;
            AppSettings.CommitTemplates.Value = commitTemplates;
            AppSettings.CommitDialogShowOnlyMyMessages.Value = showOnlyMyMessages;
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_apply_the_shared_commit_message_validation_settings()
    {
        int maxFirstLine = AppSettings.CommitValidationMaxCntCharsFirstLine;
        int maxPerLine = AppSettings.CommitValidationMaxCntCharsPerLine;
        bool secondLineEmpty = AppSettings.CommitValidationSecondLineMustBeEmpty;
        string validationRegex = AppSettings.CommitValidationRegEx;
        StubMessageBoxHost stub = new() { Result = WinFormsShims.DialogResult.No };
        WinFormsShims.ShimHost.MessageBoxHost = stub;
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        try
        {
            AppSettings.CommitValidationMaxCntCharsFirstLine.Value = 5;
            AppSettings.CommitValidationMaxCntCharsPerLine.Value = 0;
            AppSettings.CommitValidationSecondLineMustBeEmpty.Value = false;
            AppSettings.CommitValidationRegEx.Value = string.Empty;

            form.IsCommitMessageValid("Too long").Should().BeFalse();
            stub.Messages.Should().ContainSingle(message => message.Contains("too many characters", StringComparison.Ordinal));
        }
        finally
        {
            AppSettings.CommitValidationMaxCntCharsFirstLine.Value = maxFirstLine;
            AppSettings.CommitValidationMaxCntCharsPerLine.Value = maxPerLine;
            AppSettings.CommitValidationSecondLineMustBeEmpty.Value = secondLineEmpty;
            AppSettings.CommitValidationRegEx.Value = validationRegex;
            WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost { Result = WinFormsShims.DialogResult.Yes };
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FormCommit_should_format_message_ranges_with_the_current_editor_colors(bool dark, bool custom)
    {
        using DialogThemeProbe palette = new();
        ThemeId theme = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
        AppSettings.ThemeVariations = ThemeVariations.None;
        AppSettings.ThemeId = theme;
        AvaloniaThemeSettings.ApplyAppSettings();
        if (custom)
        {
            ThemePathProvider paths = new();
            Directory.CreateDirectory(paths.UserThemesDirectory!);
            theme = new ThemeId("commit-message");
            File.WriteAllText(paths.GetThemePath(theme),
                "@import url(\"dark.css\");\n.WindowText { color: #EDDBBA; }\n.ControlText { color: #FADEAF; }");
            AppSettings.ThemeId = theme;
            ThemeModule.TestAccessor.ReloadThemeSettings(new ThemeRepository(
                new ThemePersistence(new ThemeLoader(new ThemeCssUrlResolver(paths), new ThemeFileReader())), paths));
            AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        }

        ThemeModule.Settings.Theme.Id.Should().Be(theme);
        AppSettings.CommitValidationMaxCntCharsFirstLine.Value = 4;
        AppSettings.CommitValidationMaxCntCharsPerLine.Value = 3;
        AppSettings.CommitValidationSecondLineMustBeEmpty.Value = true;
        AppSettings.CommitValidationAutoWrap.Value = false;
        AppSettings.CommitValidationIndentAfterFirstLine.Value = false;
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        EditNetSpell message = form.GetTestAccessor().Message;
        message.Text = "Sample\n\nBody";
        System.Drawing.Color background = AvaloniaThemeResources.ResolveSystemColor(
            ThemeModule.Settings, dark ? System.Drawing.KnownColor.ControlLight : System.Drawing.KnownColor.Window);
        Avalonia.Media.Color warning = AvaloniaThemeResources.ToMediaColor(System.Drawing.Color.Red.AdaptForeColor(background));
        Avalonia.Media.Color normal = AvaloniaThemeResources.ToMediaColor(
            AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.WindowText));
        Avalonia.Media.Color reset = AvaloniaThemeResources.ToMediaColor(
            AvaloniaThemeResources.ResolveSystemColor(ThemeModule.Settings, System.Drawing.KnownColor.ControlText));
        if (custom)
        {
            normal.Should().Be(Avalonia.Media.Color.Parse("#EDDBBA"));
            reset.Should().Be(Avalonia.Media.Color.Parse("#FADEAF"));
        }

        IReadOnlyList<SpellCheckAdorner.TextColorRange> ranges = message.GetSpellTestAccessor().ForegroundRanges;
        ranges.Should().Contain(new SpellCheckAdorner.TextColorRange(new TextPos(0, 4), normal));
        ranges.Should().Contain(new SpellCheckAdorner.TextColorRange(new TextPos(4, 6), warning));
        ranges.Should().Contain(new SpellCheckAdorner.TextColorRange(new TextPos(8, 12), reset));
        ranges.Should().Contain(new SpellCheckAdorner.TextColorRange(new TextPos(8, 11), normal));
        ranges.Should().Contain(new SpellCheckAdorner.TextColorRange(new TextPos(11, 12), warning));
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_message_highlights_after_the_editor_dispatches_its_text_change()
    {
        AppSettings.CommitValidationMaxCntCharsFirstLine.Value = 4;
        AppSettings.CommitValidationMaxCntCharsPerLine.Value = 3;
        AppSettings.CommitValidationSecondLineMustBeEmpty.Value = false;
        AppSettings.CommitValidationAutoWrap.Value = false;
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        form.Show();
        try
        {
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
            EditNetSpell message = form.GetTestAccessor().Message;
            EditNetSpellTestSupport.Accessor editor = message.GetSpellTestAccessor();
            message.Text = "Sample\nBody";
            AssertPainted(6);
            editor.TextBox.Text = "Samples\nBody";
            AssertPainted(7);
            editor.TextBox.Text = "Samples\nOK";
            Dispatcher.UIThread.RunJobs();
            editor.ForegroundRanges.Should().OnlyContain(range => range.Range.End <= message.Text.Length);
            editor.ForegroundRanges.Should().Contain(range => range.Range.Start == 4 && range.Range.End == 7);

            void AssertPainted(int subjectLength)
            {
                Dispatcher.UIThread.RunJobs();
                using Avalonia.Media.Imaging.WriteableBitmap frame = form.CaptureRenderedFrame()
                    ?? throw new AssertionException("The Commit dialog should render.");
                editor.ForegroundRanges.Should().Contain(range => range.Range.Start == 4 && range.Range.End == subjectLength);
                editor.ForegroundRanges.Should().Contain(range => range.Range.Start == subjectLength + 4 && range.Range.End == subjectLength + 5);
                editor.RenderedForegroundRangeCount.Should().BeGreaterThanOrEqualTo(4);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public void FormCommit_should_resolve_the_bundled_message_font()
    {
        using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
        TextBox editor = form.GetTestAccessor().Message.FindControl<TextBox>("TextBox")!;
        new Avalonia.Media.Typeface(editor.FontFamily, editor.FontStyle, editor.FontWeight)
            .GlyphTypeface.FamilyName.Should().Be("Open Sans");
    }

    [AvaloniaTest]
    public void FormCommit_should_apply_commit_font_auto_wrap_and_second_line_indentation()
    {
        WinFormsShims.Font commitFont = AppSettings.CommitFont;
        int maxFirstLine = AppSettings.CommitValidationMaxCntCharsFirstLine;
        int maxPerLine = AppSettings.CommitValidationMaxCntCharsPerLine;
        bool secondLineEmpty = AppSettings.CommitValidationSecondLineMustBeEmpty;
        bool autoWrap = AppSettings.CommitValidationAutoWrap;
        bool indentAfterFirstLine = AppSettings.CommitValidationIndentAfterFirstLine;
        using WinFormsShims.Font expectedFont = new("Consolas", 13F);
        try
        {
            AppSettings.CommitFont = expectedFont;
            AppSettings.CommitValidationMaxCntCharsFirstLine.Value = 0;
            AppSettings.CommitValidationMaxCntCharsPerLine.Value = 20;
            AppSettings.CommitValidationSecondLineMustBeEmpty.Value = true;
            AppSettings.CommitValidationAutoWrap.Value = true;
            AppSettings.CommitValidationIndentAfterFirstLine.Value = true;
            FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
            try
            {
                GitUI.SpellChecker.EditNetSpell message = form.GetTestAccessor().Message;
                message.TextBoxFont.Name.Should().Be(expectedFont.Name);
                message.TextBoxFont.Size.Should().Be(expectedFont.Size);

                message.Text = "Subject\nbody words that must wrap onto another line";

                string[] lines = message.Text.ReplaceLineEndings("\n").Split('\n');
                lines[1].Should().BeEmpty();
                lines[2].Should().StartWith(" - ");
                lines.Skip(2).Should().OnlyContain(line => line.Length <= 20);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CommitFont = commitFont;
            AppSettings.CommitValidationMaxCntCharsFirstLine.Value = maxFirstLine;
            AppSettings.CommitValidationMaxCntCharsPerLine.Value = maxPerLine;
            AppSettings.CommitValidationSecondLineMustBeEmpty.Value = secondLineEmpty;
            AppSettings.CommitValidationAutoWrap.Value = autoWrap;
            AppSettings.CommitValidationIndentAfterFirstLine.Value = indentAfterFirstLine;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_a_matching_empty_term_in_selection_filter_history()
    {
        bool selectionFilterVisible = AppSettings.CommitDialogSelectionFilter;
        AppSettings.CommitDialogSelectionFilter.Value = true;
        try
        {
            FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
            try
            {
                form.Show();
                ComboBox selectionFilter = form.FindControl<ComboBox>("selectionFilter")!;
                FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
                await WaitUntilAsync(() => unstaged.GitItemStatuses.Count == 2);
                TextBox editor = selectionFilter.GetVisualDescendants().OfType<TextBox>()
                    .Single(part => part.Name == "PART_EditableTextBox");
                editor.Focus().Should().BeTrue();

                TypeFilter("^tracked");
                await WaitUntilAsync(() => selectionFilter.Items.Count == 1
                    && unstaged.SelectedGitItems.Select(item => item.Name).SequenceEqual(["tracked.txt"]));
                selectionFilter.Items.Cast<string>().Should().Equal("^tracked");

                ClearFilter();
                await WaitUntilAsync(() => unstaged.SelectedGitItems.Count() == 2);
                selectionFilter.Text.Should().BeEmpty();
                selectionFilter.Items.Cast<string>().Should().Equal(string.Empty, "^tracked");

                TypeFilter("^untracked");
                await WaitUntilAsync(() => unstaged.SelectedGitItems.Select(item => item.Name).SequenceEqual(["untracked.txt"]));
                ClearFilter();
                await WaitUntilAsync(() => unstaged.SelectedGitItems.Count() == 2);
                selectionFilter.Items.Cast<string>().Should().Equal("^untracked", string.Empty, "^tracked");

                void TypeFilter(string text)
                {
                    editor.SelectAll();
                    form.KeyTextInput(text);
                }

                void ClearFilter()
                {
                    editor.SelectAll();
                    form.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
                    form.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, keySymbol: null);
                }
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            AppSettings.CommitDialogSelectionFilter.Value = selectionFilterVisible;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_selection_filter_and_section_insets_should_follow_the_source_on_scale_changes([Values] bool dark)
    {
        using DialogThemeProbe palette = new();
        AppSettings.ThemeVariations = ThemeVariations.None;
        AppSettings.ThemeId = dark ? ThemeId.DefaultDark : ThemeId.DefaultLight;
        AvaloniaThemeSettings.ApplyAppSettings();
        bool visible = AppSettings.CommitDialogSelectionFilter;
        try
        {
            AppSettings.CommitDialogSelectionFilter.Value = true;
            using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
            try
            {
                form.Show();
                await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 2, form.FindControl<FileStatusList>("Staged")!, 0);
                ToolbarComboBox filter = form.FindControl<ToolbarComboBox>("selectionFilter")!;
                NativeToolStrip strip = form.FindControl<NativeToolStrip>("toolbarSelectionFilter")!;
                strip.GripVisible.Should().BeTrue();
                strip.TryFindResource("GitExtensionsStandaloneToolStripBackgroundBrush", form.ActualThemeVariant, out object? background).Should().BeTrue();
                strip.Background.Should().BeSameAs(background);
                strip.Items.Should().Equal(form.FindControl<Label>("toolStripLabel1")!, filter);
                CheckLayout(1, 121);
                CheckLayout(1.5, 272);
                CheckLayout(1.25, 189);
                CheckLayout(1, 121);

                void CheckLayout(double scale, int width)
                {
                    form.SetRenderScaling(scale);
                    Dispatcher.UIThread.RunJobs();
                    form.UpdateLayout();
                    (filter.Width * scale).Should().BeApproximately(width, 0.01);
                    (filter.Bounds.Width * scale).Should().BeApproximately(width, 1);
                    filter.IsEffectivelyVisible.Should().BeTrue();
                    foreach (Grid split in new[] { form.FindControl<Grid>("splitLeft")!, form.FindControl<Grid>("splitRight")! })
                    {
                        foreach (int row in new[] { 0, 2 })
                        {
                            Border frame = split.Children.OfType<Border>().Single(border => Grid.GetRow(border) == row);
                            Grid panel = split.Children.OfType<Grid>().Single(grid => Grid.GetRow(grid) == row);
                            frame.UseLayoutRounding.Should().BeTrue();
                            panel.UseLayoutRounding.Should().BeFalse();
                            panel.Margin.Should().Be(new Thickness(1 / scale));
                            frame.BorderThickness.Should().Be(panel.Margin);
                        }
                    }
                }
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            AppSettings.CommitDialogSelectionFilter.Value = visible;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_selection_filter_should_share_the_toolbar_frame_across_the_edit_and_arrow([Values] bool dark)
    {
        bool visible = AppSettings.CommitDialogSelectionFilter;
        try
        {
            AppSettings.CommitDialogSelectionFilter.Value = true;
            using FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()))
            {
                RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
            };
            form.Show();
            try
            {
                FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
                await WaitForCountsAsync(unstaged, 2, form.FindControl<FileStatusList>("Staged")!, 0);
                ComboBox filter = form.FindControl<ComboBox>("selectionFilter")!;
                filter.IsEditable.Should().BeTrue();
                Border face = filter.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
                Border arrow = filter.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "DropDownOverlay");
                TextBox edit = filter.GetVisualDescendants().OfType<TextBox>().Single(part => part.Name == "PART_EditableTextBox");
                Point park = unstaged.TranslatePoint(new Point(5, 5), form)!.Value;
                form.MouseMove(park);
                CheckFrame(false);
                foreach (double x in new[] { 40, filter.Bounds.Width - 8 })
                {
                    form.MouseMove(filter.TranslatePoint(new Point(x, 10), form)!.Value);
                    CheckFrame(true);
                    form.MouseMove(park);
                    CheckFrame(false);
                }

                edit.Focus().Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                filter.IsKeyboardFocusWithin.Should().BeTrue();
                AssertColor(face.BorderBrush, dark ? "#2864B4" : "#A0A0A0");
                filter.Text = "[";
                form.ApplySelectionFilter();
                Dispatcher.UIThread.RunJobs();
                filter.Classes.Should().Contain("file-filter-invalid");
                filter.TryFindResource("GitExtensionsInvalidFilterBackgroundBrush", form.ActualThemeVariant, out object? invalid).Should().BeTrue();
                edit.Background.Should().BeSameAs(invalid);

                void CheckFrame(bool hovered)
                {
                    Dispatcher.UIThread.RunJobs();
                    form.UpdateLayout();
                    filter.IsPointerOver.Should().Be(hovered);
                    filter.IsKeyboardFocusWithin.Should().BeFalse();
                    filter.IsDropDownOpen.Should().BeFalse();
                    double pixel = 1 / WinFormsTextMeasurer.GetRenderScaling(filter);
                    AssertColor(face.BorderBrush, hovered ? dark ? "#2864B4" : "#A0A0A0" : dark ? "#323232" : "#FFFFFF");
                    face.BorderThickness.Should().Be(new Thickness(pixel));
                    AssertColor(face.Background, dark ? "#323232" : "#FFFFFF");
                    arrow.IsVisible.Should().BeTrue();
                    arrow.BorderThickness.Should().Be(new Thickness(pixel, 0, 0, 0));
                    arrow.BorderBrush.Should().BeSameAs(face.BorderBrush);
                    if (dark && !hovered)
                    {
                        arrow.Background.Should().BeAssignableTo<Avalonia.Media.ILinearGradientBrush>();
                    }
                    else
                    {
                        AssertColor(arrow.Background, dark ? "#2F4159" : "#F0F0F0");
                    }
                }

                static void AssertColor(Avalonia.Media.IBrush? brush, string expected)
                    => brush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>().Which.Color.Should().Be(Avalonia.Media.Color.Parse(expected));
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            AppSettings.CommitDialogSelectionFilter.Value = visible;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_restore_selection_filter_and_visibility_settings()
    {
        bool selectionFilterVisible = AppSettings.CommitDialogSelectionFilter;
        bool showResetAll = AppSettings.ShowResetAllChanges;
        bool showResetWorkTree = AppSettings.ShowResetWorkTreeChanges;
        bool showCommitAndPush = AppSettings.ShowCommitAndPush;
        try
        {
            AppSettings.CommitDialogSelectionFilter.Value = true;
            AppSettings.ShowResetAllChanges.Value = false;
            AppSettings.ShowResetWorkTreeChanges.Value = false;
            AppSettings.ShowCommitAndPush.Value = false;
            FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithTwoUnstagedChanges()));
            try
            {
                form.Show();
                FormCommit.TestAccessor accessor = form.GetTestAccessor();
                ComboBox selectionFilter = form.FindControl<ComboBox>("selectionFilter")!;
                NativeToolStrip toolbarSelectionFilter = form.FindControl<NativeToolStrip>("toolbarSelectionFilter")!;
                FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
                await WaitUntilAsync(() => unstaged.GitItemStatuses.Count == 2);

                toolbarSelectionFilter.IsVisible.Should().BeTrue();
                form.FindControl<Button>("btnResetAllChanges")!.IsVisible.Should().BeFalse();
                form.FindControl<Button>("btnResetUnstagedChanges")!.IsVisible.Should().BeFalse();
                form.FindControl<Button>("CommitAndPush")!.IsVisible.Should().BeFalse();

                selectionFilter.Text = "tracked";
                form.ApplySelectionFilter();
                unstaged.SelectedGitItems.Should().ContainSingle(item => item.Name == "tracked.txt");

                selectionFilter.Text = "[";
                form.ApplySelectionFilter();
                selectionFilter.Classes.Should().Contain("file-filter-invalid");

                accessor.ExecuteCommand(FormCommit.Command.ToggleSelectionFilter).Should().BeTrue();
                toolbarSelectionFilter.IsVisible.Should().BeFalse();
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            AppSettings.CommitDialogSelectionFilter.Value = selectionFilterVisible;
            AppSettings.ShowResetAllChanges.Value = showResetAll;
            AppSettings.ShowResetWorkTreeChanges.Value = showResetWorkTree;
            AppSettings.ShowCommitAndPush.Value = showCommitAndPush;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_stage_only_files_shown_before_the_confirmation()
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateCleanRepository();
        module.SetSetting("core.hooksPath", Path.Combine(_workingDirectory, "unused-hooks"));
        ObjectId initialCommit = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "approved work\n");
        string laterFile = Path.Combine(_workingDirectory, "late.txt");

        using FormCommit form = new(new GitUICommands(_serviceContainer, module));
        IDisposable? waitForRefresh = null;
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 0);
            unstaged.GitItemFilteredStatuses.Select(item => item.Name).Should().Equal("tracked.txt");

            using UpstreamTaskDialogObserver dialogs = new(window =>
            {
                File.WriteAllText(laterFile, "not part of the approved change");
                unstaged.FindControl<Button>("btnRefresh")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                waitForRefresh = DispatcherTimer.Run(() =>
                {
                    if (unstaged.GitItemFilteredStatuses.Any(item => item.Name == "late.txt"))
                    {
                        UpstreamTaskDialogObserver.Click(window, "Stage and commit all unstaged files");
                        return false;
                    }

                    if (DateTime.UtcNow >= deadline)
                    {
                        window.Close();
                        return false;
                    }

                    return true;
                }, TimeSpan.FromMilliseconds(20));
            });
            form.GetTestAccessor().Message.Text = "Commit the reviewed files";
            Button commit = form.FindControl<Button>("Commit")!;
            await WaitUntilAsync(() => commit.IsEnabled);
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            using CancellationTokenSource deadline = new(TestTimeouts.Operation);
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            module.GetCurrentCheckout().Should().NotBe(initialCommit);
            dialogs.Count.Should().Be(1);
            dialogs.Failure.Should().BeNull();
            module.GitExecutable.GetOutput("diff-tree --no-commit-id --name-only -r -z HEAD")
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal("tracked.txt");
            module.GetAllChangedFiles().Should().ContainSingle(item => item.Name == "late.txt" && item.IsNew);
            File.ReadAllText(laterFile).Should().Be("not part of the approved change");
        }
        finally
        {
            waitForRefresh?.Dispose();
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormCommit_should_keep_one_request_through_the_native_staging_confirmation(bool closeWhileConfirming)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        TestScriptEventRecorder scripts = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateCleanRepository();
        module.SetSetting("core.hooksPath", Path.Combine(_workingDirectory, "unused-hooks"));
        ObjectId initialCommit = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "work to retain\n");
        using FormCommit form = new(new GitUICommands(_serviceContainer, module));

        form.Show();
        try
        {
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 0);
            Button commit = form.FindControl<Button>("Commit")!;
            form.GetTestAccessor().Message.Text = "The approved commit";
            await WaitUntilAsync(() => commit.IsEnabled);
            int confirmCount = 0;
            using UpstreamTaskDialogObserver dialogs = new(window =>
            {
                if (++confirmCount > 1)
                {
                    UpstreamTaskDialogObserver.Click(window, "Cancel");
                    return;
                }

                if (closeWhileConfirming)
                {
                    UpstreamTaskDialogObserver.Click(window, "Stage and commit all unstaged files");
                    form.Close();
                }
                else
                {
                    form.ClickControl(commit);
                    UpstreamTaskDialogObserver.Click(window, "Stage and commit all unstaged files");
                }
            });
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            if (closeWhileConfirming)
            {
                await form.WaitForClosePersistenceAsync();
                using CancellationTokenSource deadline = new(TestTimeouts.Operation);
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
                module.GitExecutable.GetOutput("diff --cached --name-only").Should().BeEmpty();
                module.GetCurrentCheckout().Should().Be(initialCommit);
                scripts.Events.Should().BeEmpty();
            }
            else
            {
                await WaitUntilAsync(() => module.GetCurrentCheckout() != initialCommit);
                using CancellationTokenSource deadline = new(TestTimeouts.Operation);
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
                scripts.Events.Should().Equal(ScriptEvent.BeforeCommit, ScriptEvent.AfterCommit);
            }

            dialogs.Failure.Should().BeNull();
            dialogs.Count.Should().Be(1);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task Commit_should_stop_invalid_message_validation_when_its_owner_closes()
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.UseFormCommitMessage.Value = true;
        AppSettings.CommitValidationMaxCntCharsFirstLine.Value = 5;
        AppSettings.CommitValidationMaxCntCharsPerLine.Value = 5;
        TestScriptEventRecorder scripts = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateCleanRepository();
        ObjectId initialCommit = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "staged work\n");
        module.GitExecutable.RunCommand("add tracked.txt").Should().BeTrue();
        using FormCommit form = new(new GitUICommands(_serviceContainer, module));
        WinFormsShims.IMessageBoxHost? previousHost = WinFormsShims.ShimHost.MessageBoxHost;
        form.Show();
        try
        {
            WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(new ClassicDesktopStyleApplicationLifetime());
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 0, staged, 1);
            form.GetTestAccessor().Message.Text = "An overlong subject";
            Button commit = form.FindControl<Button>("Commit")!;
            await WaitUntilAsync(() => commit.IsEnabled);
            List<WindowBase?> promptOwners = [];
            using IDisposable prompts = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                promptOwners.Add(dialog.Owner);
                if (promptOwners.Count == 1)
                {
                    form.Close();
                }
                else
                {
                    dialog.AnswerMessageBox(accept: false);
                }
            });

            form.ClickControl(commit);
            await form.WaitForClosePersistenceAsync();
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);

            promptOwners.Should().Equal(form);
            form.IsVisible.Should().BeFalse();
            module.GetCurrentCheckout().Should().Be(initialCommit);
            module.GitExecutable.GetOutput("diff --cached --name-only").Trim().Should().Be("tracked.txt");
            scripts.Events.Should().BeEmpty();
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost;
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormCommit_should_protect_the_commit_flow_while_staging_approved_files(bool closeWhileStaging)
    {
        using TranslationTestScope translation = new("");
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateCleanRepository();
        module.SetSetting("core.hooksPath", Path.Combine(_workingDirectory, "unused-hooks"));
        ObjectId initialCommit = module.GetCurrentCheckout();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "approved work\n");
        string gitDirectory = Path.Combine(_workingDirectory, ".git");
        string entered = Path.Combine(gitDirectory, "clean-filter-entered");
        string release = Path.Combine(gitDirectory, "release-clean-filter");
        GitUICommands commands = new(_serviceContainer, module);

        using FormCommit form = new(commands);
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 0);

            Directory.CreateDirectory(Path.Combine(gitDirectory, "info"));
            File.WriteAllText(Path.Combine(gitDirectory, "info", "attributes"), "tracked.txt filter=commit-test\n");
            module.SetSetting("filter.commit-test.clean", "cat; : > .git/clean-filter-entered; "
                + "i=0; while test ! -f .git/release-clean-filter && test $i -lt 150; do sleep 0.1; i=$((i+1)); done");

            Button commit = form.FindControl<Button>("Commit")!;
            EditNetSpell message = form.GetTestAccessor().Message;
            message.Text = "Commit once during staging";
            await WaitUntilAsync(() => commit.IsEnabled);
            int confirmations = 0;
            using UpstreamTaskDialogObserver dialogs = new(window =>
                UpstreamTaskDialogObserver.Click(window, ++confirmations == 1 ? "Stage and commit all unstaged files" : "Cancel"));
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => File.Exists(entered) && File.Exists(Path.Combine(gitDirectory, "index.lock")));

            bool enabledDuringStaging = commit.IsEnabled;
            if (closeWhileStaging)
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
            else
            {
                message.Focus().Should().BeTrue();
                form.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, keySymbol: null);
                form.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, keySymbol: null);
            }

            File.WriteAllText(release, string.Empty);

            dialogs.Failure.Should().BeNull();
            confirmations.Should().Be(1);
            enabledDuringStaging.Should().BeFalse();
            if (closeWhileStaging)
            {
                await WaitUntilAsync(() => module.GitExecutable.GetOutput("diff --cached --name-only -z")
                    .TrimEnd('\0') == "tracked.txt");
                using FormCommit reopened = new(commands);
                reopened.Show();
                await WaitUntilAsync(() => reopened.GetTestAccessor().Message.Text == "Commit once during staging");
                module.GetCurrentCheckout().Should().Be(initialCommit);
                reopened.Close();
                await reopened.WaitForClosePersistenceAsync();
            }
            else
            {
                await WaitUntilAsync(() => module.GetCurrentCheckout() != initialCommit);
                module.GitExecutable.GetOutput("diff-tree --no-commit-id --name-only -r -z HEAD")
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries).Should().Equal("tracked.txt");
            }
        }
        finally
        {
            File.WriteAllText(release, string.Empty);
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_stage_and_commit_changes_end_to_end()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        string lastCommitMessage = AppSettings.LastCommitMessage;
        AppSettings.CloseProcessDialog.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        ObjectId initialCommit = module.GetCurrentCheckout();
        GitUICommands commands = new(_serviceContainer, module);
        FormCommit form = new(commands);
        int commitsCreated = 0;
        form.CommitCreated += (_, _) =>
        {
            commitsCreated++;
            form.GetTestAccessor().Message.Text.Should().Be("Commit from Avalonia");
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeCommit);
        };
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")
                ?? throw new InvalidOperationException("Unstaged file list was not created.");
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")
                ?? throw new InvalidOperationException("Staged file list was not created.");
            Button stageAll = form.FindControl<Button>("toolStageAllItem")
                ?? throw new InvalidOperationException("Stage-all button was not created.");
            GitUI.SpellChecker.EditNetSpell message = form.GetTestAccessor().Message;
            Button commit = form.FindControl<Button>("Commit")
                ?? throw new InvalidOperationException("Commit button was not created.");
            Button commitAndPush = form.FindControl<Button>("CommitAndPush")
                ?? throw new InvalidOperationException("Commit-and-push button was not created.");

            await WaitForCountsAsync(unstaged, 2, staged, 0);
            stageAll.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, 0, staged, 2);

            message.Text = "Commit from Avalonia";
            await WaitUntilAsync(() => commit.IsEnabled);
            commitAndPush.IsEnabled.Should().BeTrue("FormPush is now available for the follow-up action");
            form.CaptureRenderedFrame().Should().NotBeNull("the ready-to-commit dialog should render headlessly");
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() != initialCommit);

            GitRevision revision = module.GetRevision(module.GetCurrentCheckout(), shortFormat: true, loadRefs: false);
            commitsCreated.Should().Be(1);
            revision.Subject.Should().Be("Commit from Avalonia");
            module.GetAllChangedFilesWithSubmodulesStatus().Should().BeEmpty();
            File.Exists(Path.Combine(module.WorkingDirGitDir, "COMMITMESSAGE")).Should().BeFalse();
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeCommit, ScriptEvent.AfterCommit);
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.LastCommitMessage.Value = lastCommitMessage;
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase("child", false, true)]
    [TestCase("-child", false, true)]
    [TestCase("child", true, true)]
    [TestCase("child", true, false)]
    public async Task Commit_should_stage_the_exact_gitlink_and_report_a_rejected_superproject_update(string submodulePath, bool indexLocked, bool showStageErrors)
    {
        using GitModuleTestHelper source = new("submodule-source");
        using GitModuleTestHelper parent = new("submodule-parent");
        File.WriteAllText(Path.Combine(source.Module.WorkingDir, "tracked.txt"), "original");
        source.Module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        source.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial child".Quote() }).Should().BeTrue();
        const string initialPath = "child";
        parent.Module.GitExecutable.RunCommand(new GitArgumentBuilder("submodule", gitOptions: "-c protocol.file.allow=always")
        {
            "add", "--quiet", "--", source.Module.WorkingDir.RemoveTrailingPathSeparator().Quote(), initialPath,
        }).Should().BeTrue();
        if (submodulePath != initialPath)
        {
            parent.Module.GitExecutable.RunCommand(new GitArgumentBuilder("mv") { "--", initialPath, submodulePath }).Should().BeTrue();
        }

        parent.Module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "add child".Quote() }).Should().BeTrue();
        ObjectId parentHead = parent.Module.GetCurrentCheckout();
        IGitModule child = parent.Module.GetSubmodule(submodulePath);
        child.SuperprojectModule.Should().NotBeNull();
        child.SubmodulePath.Should().Be(submodulePath);
        child.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", "user.name", "Avalonia Test".Quote() }).Should().BeTrue();
        child.GitExecutable.RunCommand(new GitArgumentBuilder("config") { "--local", "user.email", "avalonia@example.invalid" }).Should().BeTrue();
        ObjectId initialChild = child.GetCurrentCheckout();
        File.WriteAllText(Path.Combine(child.WorkingDir, "tracked.txt"), "updated");
        child.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        if (indexLocked)
        {
            File.WriteAllText(Path.Combine(parent.Module.WorkingDirGitDir, "index.lock"), string.Empty);
        }

        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CloseCommitDialogAfterCommit.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        AppSettings.StageInSuperprojectAfterCommit.Value = true;
        AppSettings.ShowErrorsWhenStagingFiles.Value = showStageErrors;
        StubMessageBoxHost messageBoxes = new() { Result = WinFormsShims.DialogResult.OK };
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxes;
        using FormCommit form = new(new GitUICommands(_serviceContainer, child));
        try
        {
            form.Show();
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitUntilAsync(() => staged.GitItemStatuses.Count == 1);
            CheckBox stageInSuperproject = form.FindControl<CheckBox>("StageInSuperproject")!;
            stageInSuperproject.IsVisible.Should().BeTrue();
            stageInSuperproject.IsChecked.Should().BeTrue();
            form.GetTestAccessor().Message.Text = "Update child";
            Button commit = form.FindControl<Button>("Commit")!;
            await WaitUntilAsync(() => commit.IsEnabled);
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => child.GetCurrentCheckout() != initialChild);
            await WaitUntilAsync(() => !form.IsVisible || messageBoxes.Messages.Count > 0);

            ObjectId childHead = child.GetCurrentCheckout();
            parent.Module.GetCurrentCheckout().Should().Be(parentHead);
            ExecutionResult index = parent.Module.GitExecutable.Execute(new GitArgumentBuilder("ls-files")
            {
                "--stage", "--", submodulePath.Quote(),
            });
            index.StandardOutput.Trim().Should().Be($"160000 {(indexLocked ? initialChild : childHead)} 0\t{submodulePath}");
            if (indexLocked && showStageErrors)
            {
                messageBoxes.Messages.Should().ContainSingle(message => message.Contains("index.lock", StringComparison.Ordinal));
            }
            else
            {
                messageBoxes.Messages.Should().BeEmpty();
            }

            form.IsVisible.Should().BeFalse("the requested close follows the successful child commit");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_apply_author_signoff_and_no_verify_end_to_end()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        bool closeCommitDialog = AppSettings.CloseCommitDialogAfterCommit;
        bool useFormCommitMessage = AppSettings.UseFormCommitMessage;
        string lastCommitMessage = AppSettings.LastCommitMessage;
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.CloseCommitDialogAfterCommit.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        ObjectId initialCommit = module.GetCurrentCheckout();
        string hookPath = Path.Combine(_workingDirectory, ".git", "hooks", "pre-commit");
        File.WriteAllText(hookPath, "#!/bin/sh\nexit 1\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                hookPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);

            form.FindControl<Button>("toolStageAllItem")!
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, 0, staged, 2);

            form.GetTestAccessor().Message.Text = "Commit with options";
            form.FindControl<TextBox>("toolAuthor")!.Text = "Custom Author <author@example.com>";
            form.FindControl<ToolStripMenuItem>("signOffToolStripMenuItem")!.IsChecked = true;
            form.FindControl<ToolStripMenuItem>("noVerifyToolStripMenuItem")!.IsChecked = true;
            form.FindControl<ComboBox>("gpgSignCommitToolStripComboBox")!.SelectedIndex = 1;
            Button commit = form.FindControl<Button>("Commit")!;
            await WaitUntilAsync(() => commit.IsEnabled);
            commit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() != initialCommit);
            GitRevision revision = module.GetRevision(module.GetCurrentCheckout(), shortFormat: false, loadRefs: false);
            revision.Author.Should().Be("Custom Author");
            revision.AuthorEmail.Should().Be("author@example.com");
            revision.Body.Should().Contain("Signed-off-by: Avalonia Test <avalonia@example.com>");
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.CloseCommitDialogAfterCommit.Value = closeCommitDialog;
            AppSettings.UseFormCommitMessage.Value = useFormCommitMessage;
            AppSettings.LastCommitMessage.Value = lastCommitMessage;
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [Test]
    public void StartCommitDialog_should_honor_pre_commit_cancellation()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        GitUICommands commands = new(_serviceContainer, module);
        commands.PreCommit += (_, e) => e.Cancel = true;

        bool result = commands.StartCommitDialog(owner: null);

        result.Should().BeFalse();
    }

    [Test]
    public void StartCommitDialog_should_register_standalone_commit_plugins_for_the_dialog_lifetime()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        GitUICommands commands = new(_serviceContainer, module);
        IGitPluginForCommit plugin = Substitute.For<IGitPluginForCommit>();
        commands.PreCommit += (_, e) => e.Cancel = true;

        PluginRegistry.PluginsRegistered.Should().BeFalse();
        lock (PluginRegistry.Plugins)
        {
            PluginRegistry.Plugins.Add(plugin);
        }

        try
        {
            bool result = commands.StartCommitDialog(owner: null);

            result.Should().BeFalse();
            plugin.Received(1).Register(commands);
            plugin.Received(1).Unregister(commands);
            PluginRegistry.PluginsRegistered.Should().BeFalse();
        }
        finally
        {
            if (PluginRegistry.PluginsRegistered)
            {
                PluginRegistry.Unregister(commands);
            }

            lock (PluginRegistry.Plugins)
            {
                PluginRegistry.Plugins.Remove(plugin);
            }
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_file_filter_editable_when_no_file_matches()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            form.UpdateLayout();

            ComboBox filter = unstaged.FindControl<ComboBox>("cboFilterComboBox")!;
            TextBox editor = filter.GetVisualDescendants().OfType<TextBox>()
                .Single(control => control.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            form.KeyTextInput("^does-not-match$");
            await WaitUntilAsync(() => unstaged.GitItemFilteredStatuses.Count == 0);

            filter.IsEffectivelyVisible.Should().BeTrue();
            editor.IsFocused.Should().BeTrue();
            unstaged.FindControl<TextBlock>("NoFiles")!.IsVisible.Should().BeFalse();

            editor.SelectAll();
            form.KeyTextInput(@"^tracked\.txt$");
            await WaitUntilAsync(() => unstaged.GitItemFilteredStatuses.Count == 1);
            unstaged.GitItemFilteredStatuses.Select(item => item.Name).Should().Equal("tracked.txt");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormCommit_reset_should_keep_the_untracked_file_and_reopen_the_selected_result(bool confirm)
    {
        AppSettings.ShowResetWorkTreeChanges.Value = true;
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            unstaged.SetFilter(@"^tracked\.txt$");
            unstaged.GitItemFilteredStatuses.Select(item => item.Name).Should().Equal("tracked.txt");

            int dialogCount = 0;
            bool? canDelete = null;
            bool? deleteSelected = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormResetChanges dialog)
                {
                    dialog.Opened += (_, _) =>
                    {
                        dialogCount++;
                        canDelete = dialog.cbDeleteNewFilesAndDirectories.IsEnabled;
                        deleteSelected = dialog.cbDeleteNewFilesAndDirectories.IsChecked;
                        Dispatcher.UIThread.Post(() => dialog.ClickControl(dialog.FindControl<Button>(confirm ? "btnReset" : "btnCancel")!));
                    };
                }
            });

            Button reset = form.FindControl<Button>("btnResetUnstagedChanges")!;
            form.UpdateLayout();
            reset.IsEffectivelyVisible.Should().BeTrue();
            reset.IsEffectivelyEnabled.Should().BeTrue();
            Point point = reset.TranslatePoint(new Point(reset.Bounds.Width / 2, reset.Bounds.Height / 2), form)!.Value;
            form.MouseMove(point, Avalonia.Input.RawInputModifiers.None);
            form.MouseDown(point, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            form.MouseUp(point, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);

            dialogCount.Should().Be(1);
            canDelete.Should().BeFalse();
            deleteSelected.Should().BeFalse();
            File.Exists(Path.Combine(_workingDirectory, "untracked.txt")).Should().BeTrue();
            await WaitForCountsAsync(unstaged, confirm ? 1 : 2, staged, 0);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }

        using FormCommit reopened = new(new GitUICommands(_serviceContainer, module));
        reopened.Show();
        try
        {
            FileStatusList unstaged = reopened.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = reopened.FindControl<FileStatusList>("Staged")!;
            await WaitUntilAsync(() => unstaged.GitItemStatuses.Any(item => item.Name == "untracked.txt"));
            staged.GitItemStatuses.Should().BeEmpty();
            unstaged.GitItemStatuses.Select(item => item.Name).Should().Contain("untracked.txt");
            unstaged.GitItemStatuses.Any(item => item.Name == "tracked.txt").Should().Be(!confirm);
            string tracked = File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).ReplaceLineEndings("\n");
            tracked.Should().Be(confirm ? "initial line\n" : "initial line\nmodified line\n");
        }
        finally
        {
            reopened.Close();
            await reopened.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePath)]
    [TestCase(DiffListSortType.FilePathFlat)]
    public async Task FormCommit_should_start_file_drag_only_from_the_file_presenter(DiffListSortType sort)
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFileFromPathAsync(Arg.Any<Uri>()).Returns(Task.FromResult<IStorageFile?>(null));
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable storageScope = FileRevealTests.InstallStorageFactory(factory);

        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = sort;
        FormCommit form = new(new GitUICommands(_serviceContainer, module)) { Width = 1200, Height = 800 };
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            await WaitForCountsAsync(unstaged, 2, staged, 0);
            form.UpdateLayout();

            Control files = sort == DiffListSortType.FilePath
                ? unstaged.FindControl<TreeView>("tvDiffFiles")!
                : unstaged.FindControl<ListBox>("lstFiles")!;
            TextBlock row = files.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "tracked.txt");
            Point rowStart = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), form)!.Value;
            form.MouseMove(rowStart, Avalonia.Input.RawInputModifiers.None);
            form.MouseDown(rowStart, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            form.MouseUp(rowStart, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            unstaged.SelectedItem!.Item.Name.Should().Be("tracked.txt");

            StackPanel toolbar = unstaged.FindControl<StackPanel>("Toolbar")!;
            Point toolbarStart = toolbar.TranslatePoint(new Point(toolbar.Bounds.Width - 20, toolbar.Bounds.Height / 2), form)!.Value;
            form.InputHitTest(toolbarStart).Should().BeSameAs(toolbar);
            Drag(toolbarStart);
            await storage.DidNotReceive().TryGetFileFromPathAsync(Arg.Any<Uri>());

            Drag(rowStart);
            string trackedPath = Path.Combine(_workingDirectory, "tracked.txt");
            await storage.Received(1).TryGetFileFromPathAsync(Arg.Is<Uri>(uri => uri.LocalPath == trackedPath));

            void Drag(Point start)
            {
                Point end = start.WithX(start.X + 10);
                form.MouseMove(start, Avalonia.Input.RawInputModifiers.None);
                form.MouseDown(start, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
                form.MouseMove(end, Avalonia.Input.RawInputModifiers.LeftMouseButton);
                Dispatcher.UIThread.RunJobs();
                form.MouseUp(end, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_stage_files_when_a_folder_row_is_double_clicked()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        string directory = Path.Combine(_workingDirectory, "selected");
        Directory.CreateDirectory(directory);
        string first = Path.Combine(directory, "first.cs");
        string second = Path.Combine(directory, "second.cs");
        File.WriteAllText(first, "first\n");
        File.WriteAllText(second, "second\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "prepare" }).Should().BeTrue();
        File.AppendAllText(first, "modified\n");
        File.AppendAllText(second, "modified\n");

        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
        try
        {
            FormCommit form = new(new GitUICommands(_serviceContainer, module));
            try
            {
                form.Show();
                FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
                FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
                await WaitForCountsAsync(unstaged, 2, staged, 0);
                form.UpdateLayout();

                TreeView tree = unstaged.FindControl<TreeView>("tvDiffFiles")!;
                TextBlock header = tree.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "selected");
                int doubleTaps = 0;
                tree.AddHandler(Avalonia.Input.InputElement.DoubleTappedEvent, (_, _) => doubleTaps++,
                    Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);

                Point point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), form)!.Value;
                form.MouseMove(point, Avalonia.Input.RawInputModifiers.None);
                using Avalonia.Input.Pointer pointer = new(Avalonia.Input.Pointer.GetNextFreeId(), PointerType.Mouse, isPrimary: true);
                // Dispatch the two native click counts without including test host scheduling in the gesture.
                Click(clickCount: 1, timestamp: 100);
                unstaged.SelectedItems.Select(item => item.Item.Name).Should().Equal("selected/first.cs", "selected/second.cs");
                Click(clickCount: 2, timestamp: 170);

                doubleTaps.Should().Be(1);
                await WaitForCountsAsync(unstaged, 0, staged, 2);
                staged.GitItemStatuses.Select(item => item.Name).Should().Equal("selected/first.cs", "selected/second.cs");

                void Click(int clickCount, ulong timestamp)
                {
                    IInputElement hit = form.InputHitTest(point) ?? throw new InvalidOperationException("The folder row is not hit-testable.");
                    PointerPointProperties pressed = new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
                    PointerPointProperties released = new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
                    pointer.Capture(hit);
                    hit.RaiseEvent(new PointerPressedEventArgs(hit, pointer, form, point, timestamp, pressed, KeyModifiers.None, clickCount));
                    IInputElement releaseSource = pointer.Captured ?? hit;
                    releaseSource.RaiseEvent(new PointerReleasedEventArgs(
                        releaseSource, pointer, form, point, timestamp + 10, released, KeyModifiers.None, MouseButton.Left));
                    pointer.Capture(null);
                }
            }
            finally
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = previousSort;
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_stage_and_unstage_selected_and_all_files()
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        GitUICommands commands = new(_serviceContainer, module);
        FormCommit form = new(commands);
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")
                ?? throw new InvalidOperationException("Unstaged file list was not created.");
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")
                ?? throw new InvalidOperationException("Staged file list was not created.");
            Button stageSelected = form.FindControl<Button>("toolStageItem")
                ?? throw new InvalidOperationException("Stage button was not created.");
            Button stageAll = form.FindControl<Button>("toolStageAllItem")
                ?? throw new InvalidOperationException("Stage-all button was not created.");
            Button unstageSelected = form.FindControl<Button>("toolUnstageItem")
                ?? throw new InvalidOperationException("Unstage button was not created.");
            Button unstageAll = form.FindControl<Button>("toolUnstageAllItem")
                ?? throw new InvalidOperationException("Unstage-all button was not created.");

            await WaitForCountsAsync(unstaged, 2, staged, 0);

            ClickFileRow(form, unstaged, unstaged.GitItemStatuses[0].Name, doubleClick: true);
            await WaitForCountsAsync(unstaged, 1, staged, 1);

            ClickFileRow(form, staged, staged.GitItemStatuses[0].Name, doubleClick: true);
            await WaitForCountsAsync(unstaged, 2, staged, 0);

            ClickFileRow(form, unstaged, unstaged.GitItemStatuses[0].Name);
            await WaitUntilAsync(() => stageSelected.IsEnabled);
            form.ClickControl(stageSelected);
            await WaitForCountsAsync(unstaged, 1, staged, 1);

            ClickFileRow(form, staged, staged.GitItemStatuses[0].Name);
            await WaitUntilAsync(() => unstageSelected.IsEnabled);
            form.ClickControl(unstageSelected);
            await WaitForCountsAsync(unstaged, 2, staged, 0);

            form.ClickControl(stageAll);
            await WaitForCountsAsync(unstaged, 0, staged, 2);

            form.ClickControl(unstageAll);
            await WaitForCountsAsync(unstaged, 2, staged, 0);

            module.GetAllChangedFilesWithSubmodulesStatus().Should().OnlyContain(item => item.Staged == StagedStatus.WorkTree);
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public async Task FormCommit_should_restore_the_source_pane_selection_after_an_index_operation(bool stage, bool emptySource)
    {
        GitModule module = CreateCleanRepository();
        string[] fileNames = ["a.txt", "b.txt", "c.txt", "d.txt"];
        foreach (string fileName in fileNames)
        {
            File.WriteAllText(Path.Combine(_workingDirectory, fileName), "initial content\n");
        }

        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "prepare" }).Should().BeTrue();
        foreach (string fileName in fileNames)
        {
            File.AppendAllText(Path.Combine(_workingDirectory, fileName), $"changed content for {fileName}\n");
        }

        if (!stage)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        }

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileStatusList source = stage ? unstaged : staged;
            FileStatusList destination = stage ? staged : unstaged;
            await WaitForCountsAsync(unstaged, stage ? 4 : 0, staged, stage ? 0 : 4);
            ClickFileRow(form, source, "b.txt");
            await WaitUntilAsync(() => ReferenceEquals(form.GetCurrentFilesList(), source));
            string[] selectedNames = emptySource ? fileNames : ["b.txt", "c.txt"];
            source.SelectedGitItems = [.. source.GitItemStatuses.Where(item => selectedNames.Contains(item.Name))];
            source.SelectedGitItems.Select(item => item.Name).Should().Equal(selectedNames);
            form.GetCurrentFilesList().Should().BeSameAs(source);

            Button action = form.FindControl<Button>(stage ? "toolStageItem" : "toolUnstageItem")!;
            action.IsEnabled.Should().BeTrue();
            action.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            int moved = selectedNames.Length;
            await WaitForCountsAsync(unstaged, stage ? 4 - moved : moved, staged, stage ? moved : 4 - moved);

            destination.GitItemStatuses.Select(item => item.Name).Should().Equal(selectedNames);
            if (emptySource)
            {
                form.GetCurrentFilesList().Should().BeSameAs(destination);
                destination.SelectedGitItems.Select(item => item.Name).Should().Equal(selectedNames);
                if (!stage)
                {
                    destination.IsKeyboardFocusWithin.Should().BeTrue();
                }
            }
            else
            {
                form.GetCurrentFilesList().Should().BeSameAs(source);
                source.SelectedGitItems.Select(item => item.Name).Should().Equal("d.txt");
                FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
                await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("changed content for d.txt", StringComparison.Ordinal));
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_preview_the_focused_selected_file_or_clear_the_diff([Values] bool staged, [Values] bool clearSelection)
    {
        GitModule module = CreateRepositoryWithTwoUnstagedChanges();
        if (staged)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        }

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList stagedList = form.FindControl<FileStatusList>("Staged")!;
            FileStatusList list = staged ? stagedList : unstaged;
            FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
            await WaitForCountsAsync(unstaged, staged ? 0 : 2, stagedList, staged ? 2 : 0);

            ClickFileRow(form, list, "tracked.txt");
            await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("modified line", StringComparison.Ordinal));
            if (clearSelection)
            {
                list.ClearSelected();
                list.HasSelection.Should().BeFalse();
                await WaitUntilAsync(() => viewer.TextEditor.Text.Length == 0, () => $"the cleared selection should empty the diff, actual: {viewer.TextEditor.Text}");
                viewer.SupportLinePatching.Should().BeFalse();
            }
            else
            {
                ClickFileRow(form, list, "untracked.txt", modifiers: RawInputModifiers.Control);
                list.SelectedGitItems.Select(item => item.Name).Should().BeEquivalentTo(["tracked.txt", "untracked.txt"]);
                list.FocusedItem?.Item.Name.Should().Be("untracked.txt");
                await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("new line", StringComparison.Ordinal),
                    () => $"the focused selection should supply the diff, actual: {viewer.TextEditor.Text}");
            }
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_preview_the_first_selected_file_when_a_folder_is_selected()
    {
        GitModule module = CreateCleanRepository();
        string folder = Path.Combine(_workingDirectory, "folder");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "first.txt"), "initial first\n");
        File.WriteAllText(Path.Combine(folder, "second.txt"), "initial second\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--all" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "prepare" }).Should().BeTrue();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "root modification\n");
        File.AppendAllText(Path.Combine(folder, "first.txt"), "first folder modification\n");
        File.AppendAllText(Path.Combine(folder, "second.txt"), "second folder modification\n");

        DiffListSortType previousSort = DiffListSortService.Instance.DiffListSorting;
        DiffListSortService.Instance.DiffListSorting = DiffListSortType.FilePath;
        FormCommit? form = null;
        try
        {
            form = new FormCommit(new GitUICommands(_serviceContainer, module));
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
            await WaitForCountsAsync(unstaged, 3, staged, 0);
            ClickFileRow(form, unstaged, "tracked.txt");
            await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("root modification", StringComparison.Ordinal));

            unstaged.SelectFileOrFolder(RelativePath.From("folder")).Should().BeTrue();
            unstaged.SelectedGitItems.Select(item => item.Name).Should().Equal("folder/first.txt", "folder/second.txt");
            await WaitUntilAsync(() => viewer.TextEditor.Text.Contains("first folder modification", StringComparison.Ordinal));
        }
        finally
        {
            DiffListSortService.Instance.DiffListSorting = previousSort;
            if (form is not null)
            {
                form.Close();
                await form.WaitForClosePersistenceAsync();
            }
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_move_focus_when_a_rescan_empties_the_active_pane([Values] bool initiallyStaged)
    {
        GitModule module = CreateCleanRepository();
        File.AppendAllText(Path.Combine(_workingDirectory, "tracked.txt"), "rescanned modification\n");
        if (initiallyStaged)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
        }

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileStatusList source = initiallyStaged ? staged : unstaged;
            FileStatusList destination = initiallyStaged ? unstaged : staged;
            await WaitForCountsAsync(unstaged, initiallyStaged ? 0 : 1, staged, initiallyStaged ? 1 : 0);
            ClickFileRow(form, source);
            source.IsKeyboardFocusWithin.Should().BeTrue();

            GitArgumentBuilder operation = initiallyStaged
                ? new GitArgumentBuilder("restore") { "--staged", "--", "tracked.txt" }
                : new GitArgumentBuilder("add") { "--", "tracked.txt" };
            module.GitExecutable.RunCommand(operation).Should().BeTrue();
            form.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
            form.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, keySymbol: null);
            await WaitForCountsAsync(unstaged, initiallyStaged ? 1 : 0, staged, initiallyStaged ? 0 : 1);

            destination.IsKeyboardFocusWithin.Should().BeTrue();
            form.GetCurrentFilesList().Should().BeSameAs(destination);
            destination.SelectedGitItem?.Name.Should().Be("tracked.txt");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_active_list_when_switching_before_selection_notifications()
    {
        GitModule module = CreateRepositoryWithStagedAndUnstagedChanges();
        File.WriteAllText(Path.Combine(_workingDirectory, "z.txt"), "second unstaged file\n");
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
            await WaitForCountsAsync(unstaged, 2, staged, 1);
            ClickFileRow(form, unstaged, "z.txt");
            ClickFileRow(form, staged);
            staged.IsKeyboardFocusWithin.Should().BeTrue();
            await WaitUntilAsync(() => ReferenceEquals(form.GetCurrentFilesList(), staged)
                && staged.SelectedItem?.Item.Name == "tracked.txt"
                && viewer.TextEditor.Text.Contains("staged line", StringComparison.Ordinal)
                && !viewer.TextEditor.Text.Contains("unstaged line", StringComparison.Ordinal),
                () => $"current staged={ReferenceEquals(form.GetCurrentFilesList(), staged)}; selected={staged.SelectedItem}; diff={viewer.TextEditor.Text}");
            unstaged.SelectedItem.Should().BeNull();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_keep_the_staged_file_current_when_clicked_as_the_lists_load()
    {
        FormCommit form = new(new GitUICommands(_serviceContainer, CreateRepositoryWithStagedAndUnstagedChanges()));
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileViewer viewer = form.FindControl<FileViewer>("SelectedDiff")!;
            await WaitForCountsAsync(unstaged, 1, staged, 1);
            ClickFileRow(form, staged);
            staged.IsKeyboardFocusWithin.Should().BeTrue();
            await WaitUntilAsync(() => ReferenceEquals(form.GetCurrentFilesList(), staged)
                && staged.SelectedItem?.Item.Name == "tracked.txt"
                && viewer.TextEditor.Text.Contains("staged line", StringComparison.Ordinal)
                && !viewer.TextEditor.Text.Contains("unstaged line", StringComparison.Ordinal),
                () => $"staged current={ReferenceEquals(form.GetCurrentFilesList(), staged)}; focused={staged.IsKeyboardFocusWithin}; selected={staged.SelectedItem}; diff={viewer.TextEditor.Text}");
            unstaged.SelectedItem.Should().BeNull();
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task FormCommit_should_show_staged_and_unstaged_changes_with_a_diff_preview()
    {
        GitModule module = CreateRepositoryWithStagedAndUnstagedChanges();
        GitUICommands commands = new(_serviceContainer, module);
        FormCommit form = new(commands);
        try
        {
            form.Show();
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")
                ?? throw new InvalidOperationException("Unstaged file list was not created.");
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")
                ?? throw new InvalidOperationException("Staged file list was not created.");
            FileViewer selectedDiff = form.FindControl<FileViewer>("SelectedDiff")
                ?? throw new InvalidOperationException("Diff viewer was not created.");
            TextEditor diffEditor = selectedDiff.TextEditor;

            await WaitUntilAsync(() =>
                unstaged.GitItemStatuses.Count == 1
                && staged.GitItemStatuses.Count == 1
                && diffEditor.Document?.Text.Contains("unstaged line", StringComparison.Ordinal) == true,
                () => $"unstaged/staged={unstaged.GitItemStatuses.Count}/{staged.GitItemStatuses.Count}; diff={diffEditor.Document?.Text}");

            form.CaptureRenderedFrame().Should().NotBeNull("the dirty-repository staging view should render headlessly");
            unstaged.SelectedItem.Should().NotBeNull();
            staged.SelectedItem.Should().BeNull("the unstaged list is selected first, matching the upstream dialog");

            ClickFileRow(form, unstaged);
            unstaged.IsKeyboardFocusWithin.Should().BeTrue();

            // The pointer supplies Enter and selection through the actual staged control.
            ClickFileRow(form, staged);
            staged.IsKeyboardFocusWithin.Should().BeTrue();
            await WaitUntilAsync(() =>
                diffEditor.Document?.Text.Contains("staged line", StringComparison.Ordinal) == true
                && diffEditor.Document.Text.Contains("unstaged line", StringComparison.Ordinal) == false,
                () => $"staged current={ReferenceEquals(form.GetCurrentFilesList(), staged)}; selected={staged.SelectedItem}; diff={diffEditor.Document?.Text}");
            staged.SelectedItem.Should().NotBeNull();
            unstaged.SelectedItem.Should().BeNull();
            FileViewerInternal selectedEditor = selectedDiff.FindControl<FileViewerInternal>("internalFileViewer")!;
            selectedEditor.OpenWithDifftool.Should().NotBeNull(
                "FormCommit should retain its external-difftool consumer action in FileViewer");

            Border toolbar = selectedDiff.FindControl<Border>("fileviewerToolbar")
                ?? throw new InvalidOperationException("The production diff toolbar was not created.");
            toolbar.IsVisible.Should().BeFalse("the original reveals its viewer toolbar on pointer movement");
            form.FocusManager.Should().NotBeNull();
            Avalonia.Input.IInputElement? focused = form.FocusManager!.GetFocusedElement();
            focused.Should().NotBeNull();
            AvaloniaEdit.Rendering.TextView textView = diffEditor.TextArea.TextView;
            Point hover = textView.TranslatePoint(new Point(textView.Bounds.Width / 2,
                Math.Min(textView.DefaultLineHeight, textView.Bounds.Height / 2)), form)
                ?? throw new InvalidOperationException("The actual diff viewport must belong to Commit.");
            form.MouseMove(hover, Avalonia.Input.RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            toolbar.IsVisible.Should().BeTrue();
            toolbar.IsEffectivelyVisible.Should().BeTrue();
            form.FocusManager!.GetFocusedElement().Should().BeSameAs(focused,
                "showing a pointer-hover toolbar must retain the user's keyboard focus");
            Point toolbarOrigin = toolbar.TranslatePoint(default, selectedDiff)!.Value;
            toolbarOrigin.Y.Should().Be(0);
            (toolbarOrigin.X + toolbar.Bounds.Width).Should().Be(selectedDiff.Bounds.Width - 40,
                "the original positions its toolbar forty pixels inside the viewer's right edge");
            StackPanel items = toolbar.Child.Should().BeOfType<StackPanel>().Which;
            items.Children.Select(control => control.Name).Should().Equal(
                "nextChangeButton", "previousChangeButton", "toolStripSeparator3",
                "increaseNumberOfLines", "decreaseNumberOfLines", "toolStripSeparator4",
                "showEntireFileButton", "showNonPrintChars", "showSyntaxHighlighting",
                "ignoreWhitespaceAtEol", "ignoreWhiteSpaces", "ignoreAllWhitespaces",
                "encodingToolStripComboBox", "settingsButton");
            foreach (Control item in items.Children.Where(item => item.IsEffectivelyVisible))
            {
                Point origin = item.TranslatePoint(default, toolbar)!.Value;
                origin.X.Should().BeGreaterThanOrEqualTo(0);
                origin.Y.Should().BeGreaterThanOrEqualTo(0);
                (origin.X + item.Bounds.Width).Should().BeLessThanOrEqualTo(toolbar.Bounds.Width);
                (origin.Y + item.Bounds.Height).Should().BeLessThanOrEqualTo(toolbar.Bounds.Height);
            }

            selectedDiff.FindControl<ComboBox>("encodingToolStripComboBox")!.SelectedItem.Should().NotBeNull(
                "the production hover handler must initialize the encoding selector itself");
            using Avalonia.Media.Imaging.WriteableBitmap frame = form.CaptureRenderedFrame()
                ?? throw new AssertionException("Commit with the real hover toolbar must render headlessly.");
            if (Environment.GetEnvironmentVariable("GITEXT_COMMIT_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                frame.Save(Path.Combine(evidence, "commit-hover-toolbar.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }

            Control next = selectedDiff.FindControl<Control>("nextChangeButton")!;
            Point overToolbar = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), form)!.Value;
            form.MouseMove(overToolbar, Avalonia.Input.RawInputModifiers.None);
            toolbar.IsVisible.Should().BeTrue("the toolbar remains visible while the pointer enters it");
            Point outside = staged.TranslatePoint(new Point(staged.Bounds.Width / 2, staged.Bounds.Height / 2), form)!.Value;
            form.MouseMove(outside, Avalonia.Input.RawInputModifiers.None);
            toolbar.IsVisible.Should().BeTrue("leaving the toolbar itself does not run the original editor leave handler");

            Point backOverEditor = textView.TranslatePoint(new Point(textView.Bounds.Width / 2, textView.Bounds.Height / 2), form)!.Value;
            form.MouseMove(backOverEditor, Avalonia.Input.RawInputModifiers.None);
            textView.IsPointerOver.Should().BeTrue("the pointer has returned to the exposed text area");
            form.MouseMove(outside, Avalonia.Input.RawInputModifiers.None);
            toolbar.IsVisible.Should().BeFalse("leaving the editor for another control hides its hover toolbar");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    private static void ClickFileRow(
        FormCommit form,
        FileStatusList list,
        string fileName = "tracked.txt",
        bool doubleClick = false,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        form.UpdateLayout();
        TreeView diffTree = list.FindControl<TreeView>("tvDiffFiles")!;
        Control row = diffTree.IsEffectivelyVisible
            ? diffTree.GetVisualDescendants().OfType<TreeViewItem>()
                .Single(container => container.DataContext is DiffTreeNode node && node.Item?.Item.Name == fileName)
            : list.FindControl<ListBox>("lstFiles")!.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(container => container.DataContext is FileStatusItem item && item.Item.Name == fileName);
        FileStatusItem? item = row.DataContext switch
        {
            FileStatusItem status => status,
            DiffTreeNode node => node.Item,
            _ => null,
        };
        item.Should().NotBeNull($"the actual pointer must target a file, not {row.DataContext?.GetType().Name}");
        item!.Item.Name.Should().Be(fileName);
        row.IsEffectivelyVisible.Should().BeTrue();
        row.Bounds.Height.Should().BeGreaterThan(0);
        Point point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), form)!.Value;
        form.MouseMove(point, modifiers);
        form.MouseDown(point, Avalonia.Input.MouseButton.Left, modifiers);
        form.MouseUp(point, Avalonia.Input.MouseButton.Left, modifiers);
        if (doubleClick)
        {
            list.SelectedGitItem.Should().BeSameAs(item.Item);
            form.MouseDown(point, Avalonia.Input.MouseButton.Left, modifiers);
            form.MouseUp(point, Avalonia.Input.MouseButton.Left, modifiers);
        }
    }

    [AvaloniaTest]
    public async Task Desktop_route_should_reset_soft_and_keep_the_index()
    {
        GitModule module = CreateRepositoryWithStagedAndUnstagedChanges();
        string previous = module.RevParse("HEAD").ToString();
        module.GitExecutable.RunCommand("commit --quiet -m second").Should().BeTrue();
        AppSettings.DontConfirmAmend.Value = true;
        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            FileStatusList staged = form.FindControl<FileStatusList>("Staged")!;
            FileStatusList unstaged = form.FindControl<FileStatusList>("Unstaged")!;
            await WaitForCountsAsync(unstaged, 1, staged, 0);
            form.GetTestAccessor().ResetSoft.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await WaitForCountsAsync(unstaged, 1, staged, 1);
            module.RevParse("HEAD").ToString().Should().Be(previous);
            staged.GitItemStatuses.Single().Name.Should().Be("tracked.txt");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    [AvaloniaTest]
    public async Task Desktop_route_should_generate_the_staged_submodule_log_and_open_the_commit_guide()
    {
        using DesktopRouteTests.RecordingShell shell = new();
        GitModule module = CreateCleanRepository();
        string path = Path.Join(_workingDirectory, "component");
        Directory.CreateDirectory(path);
        GitModule child = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), path);
        child.GitExecutable.RunCommand("init --quiet").Should().BeTrue();
        child.SetSetting("user.name", "Submodule Author");
        child.SetSetting("user.email", "author@example.invalid");
        child.GitExecutable.RunCommand("commit --allow-empty --quiet -m base").Should().BeTrue();
        File.WriteAllText(Path.Join(_workingDirectory, ".gitmodules"), "[submodule \"component\"]\n\tpath = component\n\turl = ./component\n");
        module.GitExecutable.RunCommand("add -- .gitmodules component").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet -m component").Should().BeTrue();
        child.GitExecutable.RunCommand("commit --allow-empty --quiet -m update-component").Should().BeTrue();
        module.GitExecutable.RunCommand("add -- component").Should().BeTrue();

        FormCommit form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            await WaitForCountsAsync(form.FindControl<FileStatusList>("Unstaged")!, 0, form.FindControl<FileStatusList>("Staged")!, 1);
            DropDownButton history = form.FindControl<DropDownButton>("commitMessageToolStripMenuItem")!;
            MenuFlyout flyout = (MenuFlyout)history.Flyout!;
            flyout.ShowAt(history);
            Dispatcher.UIThread.RunJobs();
            flyout.Items.OfType<MenuItem>().Single(item => item.Name == "generateListOfChangesInSubmodulesChangesToolStripMenuItem")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            flyout.Hide();
            form.GetTestAccessor().Message.Text.Should().Contain("Submodule component updated").And.Contain("update-component");

            form.PopulateCommitTemplates();
            MenuFlyout templates = (MenuFlyout)form.FindControl<DropDownButton>("commitTemplatesToolStripMenuItem")!.Flyout!;
            MenuItem conventional = templates.Items.OfType<MenuItem>().Last(item => item.Items.OfType<MenuItem>().Any());
            conventional.Items.OfType<MenuItem>().Last().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            shell.Targets.Should().ContainSingle().Which.Should().Be("https://www.conventionalcommits.org");
        }
        finally
        {
            form.Close();
            await form.WaitForClosePersistenceAsync();
        }
    }

    private GitModule CreateRepositoryWithStagedAndUnstagedChanges()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string fileName = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(fileName, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });

        File.AppendAllText(fileName, "staged line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        File.AppendAllText(fileName, "unstaged line\n");
        return module;
    }

    private GitModule CreateCleanRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        return module;
    }

    private GitModule CreateRepositoryWithTwoUnstagedChanges()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string trackedFileName = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFileName, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });

        File.AppendAllText(trackedFileName, "modified line\n");
        File.WriteAllText(Path.Combine(_workingDirectory, "untracked.txt"), "new line\n");
        return module;
    }

    private static IEnumerable<CaptureNode> Flatten(CaptureNode node)
    {
        yield return node;
        foreach (CaptureNode child in node.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }

    private static Task WaitForCountsAsync(FileStatusList unstaged, int unstagedCount, FileStatusList staged, int stagedCount)
    {
        return WaitUntilAsync(
            () => unstaged.GitItemStatuses.Count == unstagedCount && staged.GitItemStatuses.Count == stagedCount,
            () => $"expected unstaged/staged counts {unstagedCount}/{stagedCount}, actual {unstaged.GitItemStatuses.Count}/{staged.GitItemStatuses.Count}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? timeoutReason = null)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue(timeoutReason?.Invoke() ?? "the changed files and diff should load before the timeout");
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Result { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return buttons is WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel
                ? Result
                : WinFormsShims.DialogResult.OK;
        }
    }
}
