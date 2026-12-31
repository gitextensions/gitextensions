using System.ComponentModel.Design;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.UserControls.RevisionGrid;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using MediaColor = Avalonia.Media.Color;
using SourceColumnHeader = GitUI.Compat.WinFormsControls.ColumnHeader;
using SourceDataGridView = GitUI.Compat.WinFormsControls.DataGridView;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class RemotesTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private StubMessageBoxHost _messageBoxes = null!;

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

        _messageBoxes = new StubMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.RemotesTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormRemotes_should_construct()
    {
        FormRemotes form = new();

        form.GetRemoteTestAccessor().RemoteName.Should().NotBeNull();
        form.GetRemoteTestAccessor().Save.Should().NotBeNull();
        form.FindControl<ComboBox>("Url").Should().NotBeNull();
        form.FindControl<Label>("labelPushUrl")!.IsVisible.Should().BeFalse("the push url row shows only with a separate push url");
        SourceDataGridView remoteBranches = form.FindControl<SourceDataGridView>("RemoteBranches")!;
        remoteBranches.IsReadOnly.Should().BeTrue();
        remoteBranches.Columns.Select(column => column.Name).Should().Equal("BranchName", "RemoteCombo", "MergeWith");
        form.FindControl<TextBox>("PuttySshKey").Should().NotBeNull();
        form.FindControl<Control>("pnlMgtPuttySsh")!.IsVisible.Should().BeFalse("the runtime SSH backend has not been evaluated");
        Button saveDefault = form.FindControl<Button>("SaveDefaultPushPull")!;
        saveDefault.MinWidth.Should().Be(130);
        saveDefault.MinHeight.Should().Be(25);
        saveDefault.HorizontalAlignment.Should().Be(Avalonia.Layout.HorizontalAlignment.Right);
        double.IsNaN(saveDefault.Width).Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormRemotes_should_grow_the_source_auto_size_chain_for_a_separate_push_url()
    {
        FormRemotes form = new();

        form.FindControl<CheckBox>("checkBoxSepPushUrl")!.IsChecked = true;

        form.FindControl<Control>("gbMgtPanel")!.Height.Should().Be(203);
        form.FindControl<Control>("flpnlRemoteManagement")!.Height.Should().Be(181);
        form.FindControl<Control>("pnlMgtDetails")!.Height.Should().Be(138);
        form.FindControl<Control>("tblpnlMgtDetails")!.Height.Should().Be(116);
        form.FindControl<Control>("comboBoxPushUrl")!.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase("Url", "fetch")]
    [TestCase("comboBoxPushUrl", "push")]
    public async Task FormRemotes_should_generate_candidates_once_on_entry_even_when_the_list_restores_focus(string controlName, string path)
    {
        using AppSettingsTestScope settings = new();
        await RepositoryHistoryManager.Remotes.SaveRecentHistoryAsync([new("ssh://example.invalid/history.git")]);
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", "ssh://example.invalid/origin/fetch.git").Should().BeEmpty();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "set-url", "--push", "origin", "ssh://example.invalid/origin/push.git" }).Should().BeTrue();
        using FormRemotes form = new(CreateCommands(module));
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            ComboBox url = form.FindControl<ComboBox>(controlName)!;
            string expected = $"ssh://example.invalid/origin/{path}.git";
            url.Text.Should().Be(expected);
            int replacements = 0;
            url.PropertyChanged += (_, e) =>
            {
                if (e.Property == ItemsControl.ItemsSourceProperty)
                {
                    replacements++;
                }
            };

            Point arrow = url.TranslatePoint(new Point(url.Bounds.Width - 8, url.Bounds.Height / 2), form)!.Value;
            form.MouseMove(arrow);
            form.MouseDown(arrow, MouseButton.Left);
            form.MouseUp(arrow, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            url.IsDropDownOpen.Should().BeTrue();
            replacements.Should().Be(1);
            url.SelectedIndex.Should().Be(0);
            url.Text.Should().Be(expected);
            url.Items.Cast<string>().Should().Contain($"ssh://example.invalid/TO_REPLACE/{path}.git");

            url.IsDropDownOpen = false;
            Dispatcher.UIThread.RunJobs();
            replacements.Should().Be(1);
            TextBox name = form.FindControl<TextBox>("RemoteName")!;
            name.Focus().Should().BeTrue();
            name.Text = "partner";
            TextBox editor = url.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            replacements.Should().Be(2);
            url.Text.Should().Be(expected);
            url.Items.Cast<string>().Should().Contain($"ssh://example.invalid/partner/{path}.git");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("Url")]
    [TestCase("comboBoxPushUrl")]
    public async Task FormRemotes_should_suggest_and_append_remote_history_in_the_editable_url(string controlName)
    {
        using AppSettingsTestScope settings = new();
        const string prefix = "ssh://example.invalid/Team/Pro";
        const string first = prefix + "ject.git";
        const string second = prefix + "posal.git";
        const string unrelated = "ssh://example.invalid/Team/Archive.git";
        await RepositoryHistoryManager.Remotes.SaveRecentHistoryAsync([new(first), new(second), new(unrelated)]);
        GitModule module = CreateRepositoryWithCommit();
        using FormRemotes form = new(CreateCommands(module));
        try
        {
            form.Show();
            form.FindControl<CheckBox>("checkBoxSepPushUrl")!.IsChecked = true;
            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            ComboBox url = form.FindControl<ComboBox>(controlName)!;
            TextBox editor = url.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.SelectAll();
            form.KeyTextInput(prefix);
            Dispatcher.UIThread.RunJobs();

            string[] matching = url.Items.Cast<string>().Where(item => item.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            matching.Should().BeEquivalentTo(new[] { first, second });
            Popup suggestions = url.GetLogicalDescendants().OfType<Popup>().Single(popup =>
                popup.IsOpen && ReferenceEquals(popup.PlacementTarget, editor));
            ListBox list = suggestions.Child.Should().BeOfType<ListBox>().Which;
            list.Items.Cast<string>().Should().Equal(matching);
            url.Text.Should().Be(matching[0]);
            (editor.SelectionStart, editor.SelectionEnd).Should().Be((prefix.Length, matching[0].Length));
            url.Items.Cast<string>().Should().Contain(unrelated);
            url.IsDropDownOpen.Should().BeFalse();

            form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            url.Text.Should().Be(matching[1]);
            suggestions.IsOpen.Should().BeFalse();
            form.IsVisible.Should().BeTrue();

            editor.SelectAll();
            form.KeyTextInput(prefix);
            Dispatcher.UIThread.RunJobs();
            suggestions.IsOpen.Should().BeTrue();
            form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            url.Text.Should().Be(prefix);
            suggestions.IsOpen.Should().BeFalse();
            form.IsVisible.Should().BeTrue();

            editor.SelectAll();
            form.KeyTextInput(prefix[..^1]);
            Dispatcher.UIThread.RunJobs();
            suggestions.IsOpen.Should().BeTrue();
            Control suggestion = list.ContainerFromIndex(1)!;
            TopLevel popupRoot = TopLevel.GetTopLevel(suggestion)!;
            Point click = suggestion.TranslatePoint(new Rect(suggestion.Bounds.Size).Center, popupRoot)!.Value;
            popupRoot.MouseDown(click, MouseButton.Left);
            popupRoot.MouseUp(click, MouseButton.Left);
            url.Text.Should().Be(matching[1]);
            suggestions.IsOpen.Should().BeFalse();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_use_existing_translation_keys_once()
    {
        FormRemotes form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "$this", "Text", "Remote repositories");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "tabPage1", "Text", "Remote repositories");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "tabPage2", "Text", "Default pull behavior (fetch & merge)");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label1", "Text", "&Name");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label2", "Text", "&Url");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "labelPushUrl", "Text", "&Push Url");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "lblRemoteColor", "Text", "Color");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "checkBoxSepPushUrl", "Text", "Sep&arate Push Url");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "gbMgtPanel", "Text", "Create New Remote");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "Save", "Text", "&Save changes");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "btnRemoteColor", "Text", "Set &color");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "btnRemoteColorReset", "Text", "Default color");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "LoadSSHKey", "Text", "&Load SSH key");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "SshBrowse", "Text", "Brows&e...");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "TestConnection", "Text", "&Test connection");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label3", "Text", "Private &key file");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "SaveDefaultPushPull", "Text", "&Save changes");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label4", "Text", "&Local branch name");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label5", "Text", "&Remote repository");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "label6", "Text", "&Default merge with");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "lblRemotePrefix", "Text", "Prefix");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "BranchName", "HeaderText", "Local branch name");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "RemoteCombo", "HeaderText", "Remote repository");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "MergeWith", "HeaderText", "Default merge with");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "_lvgEnabledHeader", "Text", "Active");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "_lvgDisabledHeader", "Text", "Inactive");
        translation.Received(1).AddTranslationItem(nameof(FormRemotes), "_questionDeleteRemote", "Text", "Are you sure you want to delete this remote?");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public async Task FormRemotes_should_add_toggle_and_delete_a_remote()
    {
        using DialogThemeProbe palette = new();
        GitModule module = CreateRepositoryWithCommit();
        IGitUICommands commands = CreateCommands(module);
        string url = Path.Combine(_workingDirectory, "other");
        Directory.CreateDirectory(url);

        FormRemotes form = new(commands);
        form.Show();
        try
        {
            form.FindControl<Control>("pnlMgtPuttySsh")!.IsVisible.Should().Be(OperatingSystem.IsWindows() && GitSshHelpers.IsPlink);
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();

            // No remotes yet: the management panel creates a new one.
            accessor.Delete.IsEnabled.Should().BeFalse();
            accessor.ToggleState.IsEnabled.Should().BeFalse();

            accessor.RemoteName.Text = "origin";
            form.FindControl<ComboBox>("Url")!.Text = url;

            // Answer "No" to the auto-configure question.
            _messageBoxes.NextYesNoResult = WinFormsShims.DialogResult.No;
            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetRemoteNames().Should().Contain("origin");
            accessor.RemoteCount.Should().Be(1);
            accessor.RemoteGroupHeaders.Should().Equal("Active");
            accessor.Delete.IsEnabled.Should().BeTrue("the saved remote is selected again");
            ListBox remotes = form.FindControl<ListBox>("Remotes")!;
            palette.Check(() => remotes.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "Active").Foreground,
                "GitExtensionsNativeListGroupHeadingBrush");
            remotes.BorderThickness.Should().Be(new Thickness(1));
            Grid header = (Grid)remotes.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "Active").Parent!;
            header.Height.Should().Be(21);
            palette.Check(() => header.Children.OfType<Border>().Single().Background, "GitExtensionsNativeListGroupDividerBrush");
            palette.Check(() => remotes.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "origin").Foreground,
                "GitExtensionsKnownColorWindowTextBrush");

            // Deactivate: the remote becomes invisible to git.
            accessor.ToggleState.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.GetRemoteNames().Should().NotContain("origin");
            accessor.RemoteCount.Should().Be(1, "the inactive remote stays listed");
            accessor.RemoteGroupHeaders.Should().Equal("Inactive");
            palette.Check(() => remotes.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "Inactive").Foreground,
                "GitExtensionsNativeListGroupHeadingBrush");
            palette.Check(() => remotes.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "origin").Foreground,
                "GitExtensionsKnownColorGrayTextBrush");

            // Activate again.
            accessor.ToggleState.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.GetRemoteNames().Should().Contain("origin");

            // Delete after confirming.
            _messageBoxes.NextYesNoResult = WinFormsShims.DialogResult.Yes;
            accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.GetRemoteNames().Should().BeEmpty();
            form.FindControl<ListBox>("Remotes")!.ItemCount.Should().Be(0);
        }
        finally
        {
            form.Close();
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(url);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormRemotes_should_keep_the_remote_and_its_refs_when_config_is_already_locked(bool useLinkedWorktree)
    {
        GitModule module = CreateRepositoryWithCommit();
        module.GitExecutable.RunCommand("remote add origin https://example.invalid/origin.git").Should().BeTrue();
        module.GitExecutable.RunCommand("remote add upstream https://example.invalid/upstream.git").Should().BeTrue();
        module.GitExecutable.RunCommand("update-ref refs/remotes/origin/main HEAD").Should().BeTrue();
        string lockPath = Path.Combine(_workingDirectory, ".git", "config.lock");
        GitModule dialogModule = module;
        if (useLinkedWorktree)
        {
            string worktreePath = Path.Combine(_workingDirectory, "linked worktree");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--detach", worktreePath.Quote() }).Should().BeTrue();
            dialogModule = new GitModule(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), worktreePath);
        }

        using FormRemotes form = new(CreateCommands(dialogModule));
        form.Show();
        try
        {
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteName.Text.Should().Be("origin");
            File.WriteAllText(lockPath, string.Empty);

            Action delete = () => accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            delete.Should().NotThrow();

            accessor.RemoteName.Text.Should().Be("origin");
            accessor.Delete.IsEnabled.Should().BeTrue();
            module.GetRemoteNames().Should().BeEquivalentTo("origin", "upstream");
            module.GitExecutable.GetOutput("show-ref --verify refs/remotes/origin/main").Should().Contain("refs/remotes/origin/main");
            _messageBoxes.Messages.Should().Contain(message => message.Contains(lockPath, StringComparison.OrdinalIgnoreCase));

            File.Delete(lockPath);
            delete();

            module.GetRemoteNames().Should().Equal("upstream");
            accessor.RemoteName.Text.Should().Be("upstream");
            module.GitExecutable.RunCommand("show-ref --verify --quiet refs/remotes/origin/main", throwOnErrorExit: false).Should().BeFalse();
        }
        finally
        {
            File.Delete(lockPath);
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_show_Git_errors_when_a_confirmed_remote_was_removed_externally()
    {
        GitModule module = CreateRepositoryWithCommit();
        module.GitExecutable.RunCommand("remote add origin https://example.invalid/origin.git").Should().BeTrue();
        module.GitExecutable.RunCommand("remote add upstream https://example.invalid/upstream.git").Should().BeTrue();
        using FormRemotes form = new(CreateCommands(module));
        form.Show();
        try
        {
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteName.Text.Should().Be("origin");
            _messageBoxes.BeforeYesNo = () => module.GitExecutable.RunCommand("remote remove origin").Should().BeTrue();

            Action delete = () => accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            delete.Should().NotThrow();

            module.GetRemoteNames().Should().Equal("upstream");
            accessor.RemoteName.Text.Should().Be("origin");
            _messageBoxes.Messages.Should().Contain(message => message.Contains("No such remote", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_delete_the_remote_selected_before_confirmation()
    {
        GitModule module = CreateRepositoryWithCommit();
        module.GitExecutable.RunCommand("remote add origin https://example.invalid/origin.git").Should().BeTrue();
        module.GitExecutable.RunCommand("remote add upstream https://example.invalid/upstream.git").Should().BeTrue();
        using FormRemotes form = new(CreateCommands(module));
        form.Show();
        try
        {
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteName.Text.Should().Be("origin");
            ListBox remotes = form.FindControl<ListBox>("Remotes")!;
            _messageBoxes.BeforeYesNo = () =>
            {
                remotes.SelectedIndex = remotes.ItemCount - 1;
                accessor.RemoteName.Text.Should().Be("upstream");
            };

            accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetRemoteNames().Should().Equal("upstream");
            accessor.RemoteName.Text.Should().Be("upstream");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormRemotes_should_own_one_delete_confirmation_while_open(bool close)
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", _workingDirectory).Should().BeEmpty();
        module.AddRemote("upstream", _workingDirectory).Should().BeEmpty();
        module.GitExecutable.RunCommand("update-ref refs/remotes/origin/main HEAD").Should().BeTrue();
        using FormRemotes form = new(CreateCommands(module));
        form.Show();
        FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();

        int confirmations = 0;
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            confirmations++;
            if (!close)
            {
                form.ClickControl(accessor.Delete);
            }

            dialog.AnswerMessageBox(accept: true);
            if (close)
            {
                form.Close();
            }
        });
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(accessor.Delete);

            confirmations.Should().Be(1);
            if (close)
            {
                form.IsVisible.Should().BeFalse();
                module.GetRemoteNames().Should().BeEquivalentTo("origin", "upstream");
                module.GitExecutable.RunCommand("show-ref --verify --quiet refs/remotes/origin/main").Should().BeTrue();
            }
            else
            {
                module.GetRemoteNames().Should().Equal("upstream");
                accessor.RemoteName.Text.Should().Be("upstream");
            }
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("Project.git", true)]
    [TestCase("project.git", false)]
    [TestCase("", false)]
    public async Task FormRemotes_should_preserve_a_separate_case_sensitive_push_path(string pushPath, bool keepSeparate)
    {
        GitModule module = CreateRepositoryWithCommit();
        string remoteDirectory = $"ssh://git@example.invalid/{Guid.NewGuid():N}/";
        string fetchUrl = remoteDirectory + "project.git";
        string pushUrl = pushPath.Length == 0 ? string.Empty : remoteDirectory + pushPath;
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", fetchUrl }).Should().BeTrue();
        FormRemotes form = new(CreateCommands(module));
        try
        {
            form.Show();
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteName.Text.Should().Be("origin");
            CheckBox separate = form.FindControl<CheckBox>("checkBoxSepPushUrl")!;
            ComboBox push = form.FindControl<ComboBox>("comboBoxPushUrl")!;
            separate.IsChecked = true;
            push.Text = pushUrl;
            _messageBoxes.NextYesNoResult = WinFormsShims.DialogResult.No;
            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GitExecutable.GetOutput("remote get-url origin").Trim().Should().Be(fetchUrl);
            module.GitExecutable.GetOutput("remote get-url --push origin").Trim().Should().Be(keepSeparate ? pushUrl : fetchUrl);
            separate.IsChecked.Should().Be(keepSeparate);
        }
        finally
        {
            form.Close();
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(fetchUrl);
            if (keepSeparate)
            {
                await RepositoryHistoryManager.Remotes.RemoveRecentAsync(pushUrl);
            }
        }
    }

    [AvaloniaTest]
    [TestCase("renamed", false)]
    [TestCase("upstream", false)]
    [TestCase("renamed", true)]
    public async Task FormRemotes_should_write_new_settings_only_after_the_remote_rename_succeeds(string newName, bool lockConfig)
    {
        GitModule module = CreateRepositoryWithCommit();
        string remoteDirectory = $"ssh://git@example.invalid/{Guid.NewGuid():N}/";
        string originalUrl = remoteDirectory + "origin.git";
        string upstreamUrl = remoteDirectory + "upstream.git";
        string editedUrl = remoteDirectory + "edited.git";
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", originalUrl }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "upstream", upstreamUrl }).Should().BeTrue();
        module.GitExecutable.RunCommand("config branch.main.remote origin").Should().BeTrue();
        string lockPath = Path.Combine(_workingDirectory, ".git", "config.lock");
        bool succeeds = newName == "renamed" && !lockConfig;
        FormRemotes form = new(CreateCommands(module));
        try
        {
            form.Show();
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteName.Text.Should().Be("origin");
            accessor.RemoteName.Text = newName;
            form.FindControl<ComboBox>("Url")!.Text = editedUrl;
            _messageBoxes.NextYesNoResult = WinFormsShims.DialogResult.No;
            if (lockConfig)
            {
                File.WriteAllText(lockPath, string.Empty);
            }

            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.GitExecutable.GetOutput("remote get-url upstream").Trim().Should().Be(upstreamUrl);
            if (succeeds)
            {
                module.GetRemoteNames().Should().BeEquivalentTo(new[] { "renamed", "upstream" });
                module.GitExecutable.GetOutput("remote get-url renamed").Trim().Should().Be(editedUrl);
                module.GitExecutable.GetOutput("config --get branch.main.remote").Trim().Should().Be("renamed");
                accessor.RemoteName.Text.Should().Be("renamed");
            }
            else
            {
                module.GetRemoteNames().Should().BeEquivalentTo(new[] { "origin", "upstream" });
                module.GitExecutable.GetOutput("remote get-url origin").Trim().Should().Be(originalUrl);
                module.GitExecutable.GetOutput("config --get branch.main.remote").Trim().Should().Be("origin");
                accessor.RemoteName.Text.Should().Be("origin");
                string expectedError = lockConfig ? "lock" : newName;
                _messageBoxes.Messages.Should().Contain(message => message.Contains(expectedError, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            File.Delete(lockPath);
            form.Close();
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(originalUrl);
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(editedUrl);
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_size_shared_label_columns_to_the_translated_private_key_caption()
    {
        GitModule module = CreateRepositoryWithCommit();
        using FormRemotes form = new(CreateCommands(module));
        form.FindControl<Label>("label3")!.Content = "Datei mit dem privaten SSH-Schlüssel für das Repository";
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            Grid details = form.FindControl<Grid>("tblpnlMgtDetails")!;
            Grid ssh = form.FindControl<Grid>("tableLayoutPanel1")!;
            details.ColumnDefinitions[0].Width.Value.Should().BeGreaterThan(106);
            ssh.ColumnDefinitions[0].Width.Should().Be(details.ColumnDefinitions[0].Width);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_sort_pull_behaviors_by_merge_branch_and_preserve_selection()
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", Path.Combine(_workingDirectory, "other")).Should().BeEmpty();
        module.GitExecutable.RunCommand("branch zebra").Should().BeTrue();
        module.SetSetting("branch.main.remote", "origin");
        module.SetSetting("branch.main.merge", "refs/heads/zebra");
        module.SetSetting("branch.zebra.remote", "origin");
        module.SetSetting("branch.zebra.merge", "refs/heads/main");
        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ListBox branches = form.FindControl<ListBox>("RemoteBranches")!;
            SourceColumnHeader mergeWith = form.FindControl<SourceColumnHeader>("MergeWith")!;
            IGitRef originalSelection = branches.SelectedItem.Should().BeAssignableTo<IGitRef>().Subject;
            originalSelection.LocalName.Should().Be("main");
            BranchNames().Should().Equal("main", "zebra");
            branches.Items.Cast<IGitRef>().Select(branch => branch.MergeWith).Should().Equal("zebra", "main");
            Point header = mergeWith.TranslatePoint(new Rect(mergeWith.Bounds.Size).Center, form)!.Value;

            ClickHeader();
            BranchNames().Should().Equal("zebra", "main");
            branches.SelectedItem.Should().BeSameAs(originalSelection);

            ClickHeader();
            BranchNames().Should().Equal("main", "zebra");
            branches.SelectedItem.Should().BeSameAs(originalSelection);

            IEnumerable<string> BranchNames() => branches.Items.Cast<IGitRef>().Select(branch => branch.LocalName);

            void ClickHeader()
            {
                form.MouseDown(header, MouseButton.Left);
                form.MouseUp(header, MouseButton.Left);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormRemotes_should_size_the_remote_column_to_content_and_debounce_viewport_resizes()
    {
        GitModule module = CreateRepositoryWithCommit();
        string longRemoteName = $"remote-{new string('x', 80)}";
        module.AddRemote(longRemoteName, Path.Combine(_workingDirectory, "other")).Should().BeEmpty();

        FormRemotes form = new(CreateCommands(module));
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            ListBox remotes = form.FindControl<ListBox>("Remotes")!;
            SourceColumnHeader column = form.FindControl<SourceColumnHeader>("columnHeader1")!;
            column.SourceWidth.Should().BeGreaterThan(remotes.Bounds.Width,
                "content wider than the viewport must retain its measured width");

            remotes.Width = 800;
            Dispatcher.UIThread.RunJobs();
            double widthBeforeDebounce = column.SourceWidth;
            widthBeforeDebounce.Should().BeLessThan(remotes.Bounds.Width - 4);

            await Task.Delay(200);
            Dispatcher.UIThread.RunJobs();
            column.SourceWidth.Should().BeApproximately(remotes.Bounds.Width - 4, 0.01,
                "the debounced resize must expand a narrower content column to the viewport");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormRemotes_default_pull_tab_should_save_the_tracking_remote()
    {
        GitModule module = CreateRepositoryWithCommit();
        string url = Path.Combine(_workingDirectory, "other");
        Directory.CreateDirectory(url);
        module.AddRemote("origin", url).Should().BeEmpty();

        IGitUICommands commands = CreateCommands(module);

        FormRemotes form = new(commands) { PreselectLocalOnLoad = "main" };
        form.Show();
        try
        {
            form.GetRemoteTestAccessor().TabControl.SelectedItem.Should().Be(form.FindControl<TabItem>("tabPage2"),
                "preselecting a local branch opens the default pull behavior tab");

            SourceDataGridView remoteBranches = form.FindControl<SourceDataGridView>("RemoteBranches")!;
            remoteBranches.ItemCount.Should().Be(1);
            (remoteBranches.SelectedItem as IGitRef)!.LocalName.Should().Be("main");
            form.FindControl<TextBox>("LocalBranchNameEdit")!.Text.Should().Be("main");

            ComboBox remoteRepositoryCombo = form.FindControl<ComboBox>("RemoteRepositoryCombo")!;
            remoteRepositoryCombo.SelectedItem = "origin";
            form.FindControl<ComboBox>("DefaultMergeWithCombo")!.Text = "integration";

            // Committing happens when the combo loses focus, like the WinForms Validated event.
            remoteRepositoryCombo.Focus();
            form.FindControl<TextBox>("LocalBranchNameEdit")!.Focus();
            await WaitUntilAsync(() => module.GetSetting("branch.main.remote") == "origin");

            module.GetSetting("branch.main.merge").Should().Be("refs/heads/integration");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("origin")]
    [TestCase("Origin")]
    public void FormRemotes_should_select_the_exact_configured_tracking_remote(string trackingRemote)
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", Path.Combine(_workingDirectory, "first")).Should().BeEmpty();
        module.AddRemote("Origin", Path.Combine(_workingDirectory, "second")).Should().BeEmpty();
        module.SetSetting("branch.main.remote", trackingRemote);
        module.SetSetting("branch.main.merge", "refs/heads/integration");
        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();

            ComboBox remote = form.FindControl<ComboBox>("RemoteRepositoryCombo")!;
            remote.Items.OfType<string>().Should().Contain(["origin", "Origin"]);
            remote.SelectedItem.Should().Be(trackingRemote);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("origin")]
    [TestCase("team/review")]
    public void FormRemotes_default_merge_dropdown_should_only_include_the_selected_remotes_branches(string remoteName)
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote(remoteName, Path.Combine(_workingDirectory, "first")).Should().BeEmpty();
        module.AddRemote(remoteName + "-archive", Path.Combine(_workingDirectory, "second")).Should().BeEmpty();
        module.AddRemote("backup", Path.Combine(_workingDirectory, "third")).Should().BeEmpty();
        module.SetSetting("branch.main.remote", remoteName);
        module.SetSetting("branch.main.merge", "refs/heads/integration");

        string head = module.GetCurrentCheckout().ToString();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { $"refs/remotes/{remoteName}/integration", head }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { $"refs/remotes/{remoteName}-archive/archived", head }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { $"refs/remotes/backup/{remoteName}-related", head }).Should().BeTrue();

        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox merge = form.FindControl<ComboBox>("DefaultMergeWithCombo")!;
            merge.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();

            merge.IsDropDownOpen.Should().BeTrue();
            merge.Items.OfType<string>().Should().Equal(string.Empty, "integration");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("previous-remote", false)]
    [TestCase("previous-remote", true)]
    [TestCase(".", false)]
    public void FormRemotes_should_preserve_an_unlisted_tracking_remote_until_it_is_edited(string savedRemote, bool editMerge)
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", Path.Combine(_workingDirectory, "other")).Should().BeEmpty();
        module.GitExecutable.RunCommand("branch release").Should().BeTrue();
        module.SetSetting("branch.main.remote", savedRemote);
        module.SetSetting("branch.main.merge", "refs/heads/original");
        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            SourceDataGridView branches = form.FindControl<SourceDataGridView>("RemoteBranches")!;
            ComboBox remote = form.FindControl<ComboBox>("RemoteRepositoryCombo")!;
            ComboBox merge = form.FindControl<ComboBox>("DefaultMergeWithCombo")!;
            ((IGitRef)branches.SelectedItem!).LocalName.Should().Be("main");
            remote.SelectedItem.Should().Be(string.Empty);
            merge.Text.Should().Be("original");
            if (editMerge)
            {
                merge.Text = "integration";
            }

            branches.SelectedItem = branches.Items.Cast<IGitRef>().Single(branch => branch.LocalName == "release");
            Dispatcher.UIThread.RunJobs();

            module.GetSetting("branch.main.remote").Should().Be(savedRemote);
            module.GetSetting("branch.main.merge").Should().Be(editMerge ? "refs/heads/integration" : "refs/heads/original");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormRemotes_should_keep_the_selected_tracking_edit_when_Git_rejects_it()
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", Path.Combine(_workingDirectory, "other")).Should().BeEmpty();
        module.GitExecutable.RunCommand("branch release").Should().BeTrue();
        string lockPath = Path.Combine(_workingDirectory, ".git", "config.lock");
        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        SourceDataGridView branches = form.FindControl<SourceDataGridView>("RemoteBranches")!;
        ComboBox remote = form.FindControl<ComboBox>("RemoteRepositoryCombo")!;
        ComboBox merge = form.FindControl<ComboBox>("DefaultMergeWithCombo")!;
        IGitRef main = (IGitRef)branches.SelectedItem!;
        IGitRef release = branches.Items.Cast<IGitRef>().Single(branch => branch.LocalName == "release");
        File.WriteAllText(lockPath, string.Empty);
        try
        {
            remote.SelectedItem = "origin";
            branches.SelectedItem = release;

            branches.SelectedItem.Should().BeSameAs(main);
            remote.SelectedItem.Should().Be("origin");
            module.GetSetting("branch.main.remote").Should().BeEmpty();
            module.GetSetting("branch.release.remote").Should().BeEmpty();
            _messageBoxes.Messages.Should().ContainSingle().Which.Replace('\\', '/').Should().Contain(".git/config");
        }
        finally
        {
            File.Delete(lockPath);
        }

        remote.Focus().Should().BeTrue();
        form.FindControl<TextBox>("LocalBranchNameEdit")!.Focus().Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        module.GetSetting("branch.main.remote").Should().Be("origin");
        module.GetSetting("branch.main.merge").Should().Be("refs/heads/main");
        module.GetSetting("branch.release.remote").Should().BeEmpty();
        merge.Text.Should().Be("main");
        ListBoxItem row = (ListBoxItem)branches.ContainerFromItem(main)!;
        ((Grid)row.Presenter!.Child!).Children.OfType<TextBlock>().Select(cell => cell.Text)
            .Should().Equal("main", "origin", "main");
    }

    [AvaloniaTest]
    public async Task FormRemotes_should_keep_the_default_merge_ref_when_only_the_remote_changes()
    {
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", Path.Combine(_workingDirectory, "other")).Should().BeEmpty();
        using FormRemotes form = new(CreateCommands(module)) { PreselectLocalOnLoad = "main" };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ComboBox remote = form.FindControl<ComboBox>("RemoteRepositoryCombo")!;
            ComboBox merge = form.FindControl<ComboBox>("DefaultMergeWithCombo")!;
            remote.SelectedItem.Should().Be(string.Empty);
            merge.Text.Should().BeNullOrEmpty();
            remote.SelectedItem = "origin";
            remote.Focus().Should().BeTrue();
            form.FindControl<TextBox>("LocalBranchNameEdit")!.Focus().Should().BeTrue();

            await WaitUntilAsync(() => module.GetSetting("branch.main.remote") == "origin");
            module.GetSetting("branch.main.merge").Should().Be("refs/heads/main");

            remote.SelectedItem = string.Empty;
            remote.Focus().Should().BeTrue();
            form.FindControl<TextBox>("LocalBranchNameEdit")!.Focus().Should().BeTrue();
            await WaitUntilAsync(() => string.IsNullOrEmpty(module.GetSetting("branch.main.remote")));
            module.GetSetting("branch.main.merge").Should().Be("refs/heads/main");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormRemotes_should_save_and_render_a_remote_color()
    {
        GitModule module = CreateRepositoryWithCommit();
        string url = Path.Combine(_workingDirectory, "other");
        Directory.CreateDirectory(url);
        module.AddRemote("origin", url).Should().BeEmpty();

        FormRemotes form = new(CreateCommands(module));
        form.Show();
        try
        {
            FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
            accessor.RemoteColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => form.OwnedWindows.Any(window => window.IsVisible));
            Window colorDialog = form.OwnedWindows.Single(window => window.IsVisible);
            colorDialog.GetVisualDescendants().OfType<ColorView>().Single().Color = MediaColor.Parse("#123456");
            colorDialog.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => accessor.RemoteColor.Content is Border);
            form.FindControl<TextBox>("PuttySshKey")!.Text = "C:\\keys\\origin.ppk";
            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetSetting("remote.origin.color").Should().Be("#123456");
            module.GetSetting("remote.origin.puttykeyfile").Should().Be("C:\\keys\\origin.ppk");
            accessor.RemoteColor.Content.Should().BeOfType<Border>()
                .Which.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>()
                .Which.Color.Should().Be(MediaColor.Parse("#123456"));

            ITranslation translation = Substitute.For<ITranslation>();
            form.AddTranslationItems(translation);
            translation.Received(1).AddTranslationItem(nameof(FormRemotes), "btnRemoteColor", "Text", "Set &color");
            accessor.RemoteColor.Content.Should().BeOfType<Border>();

            module.ResetRemoteColors();
            GitRef remoteRef = new(module, ObjectId.Random(), "refs/remotes/origin/main", remote: "origin");
            RevisionGridRefRenderer.RefLabelControl label = RevisionRefLabelFixture.Render([remoteRef])
                .Should().ContainSingle()
                .Which.Should().BeOfType<RevisionGridRefRenderer.RefLabelControl>().Subject;
            label.RefBrush.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>()
                .Which.Color.Should().Be(MediaColor.Parse("#123456"));

            accessor.RemoteColorReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            module.GetSetting("remote.origin.color").Should().BeEmpty();

            form.CaptureRenderedFrame().Should().NotBeNull("the complete remotes dialog should render headlessly");

            TabControl tabs = form.FindControl<TabControl>("tabControl1")!;
            Control remotePage = form.FindControl<Control>("tabPage1")!;
            Control remoteListPanel = form.FindControl<Control>("panel1")!;
            Control managementContainer = form.FindControl<Control>("pnlManagementContainer")!;
            Control managementGroup = form.FindControl<Control>("gbMgtPanel")!;

            tabs.Classes.Should().Contain("gitextensions-native-tabs");
            tabs.Bounds.Should().Be(new Avalonia.Rect(0, 0, 934, 306));
            remotePage.Should().BeOfType<GitUI.Compat.WinFormsControls.TabPage>();
            remoteListPanel.Should().BeOfType<GitUI.Compat.WinFormsControls.Panel>();
            remoteListPanel.Bounds.Size.Should().Be(new Avalonia.Size(350, 266));
            managementContainer.Bounds.Size.Should().Be(new Avalonia.Size(570, 266));
            managementGroup.Should().BeOfType<GitUI.Compat.WinFormsControls.GroupBox>();
            managementGroup.Bounds.Size.Should().Be(new Avalonia.Size(554, 172));
        }
        finally
        {
            form.Close();
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(url);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormRemotes_should_keep_the_saved_color_when_the_picker_is_cancelled(bool escape)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AlwaysShowAdvOpt.Value = true;
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", _workingDirectory).Should().BeEmpty();
        module.SetSetting("remote.origin.color", "#123456");

        using FormRemotes form = new(CreateCommands(module));
        form.Show();
        FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
        accessor.RemoteColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => form.OwnedWindows.Any(window => window.IsVisible));
        Window colorDialog = form.OwnedWindows.Single(window => window.IsVisible);
        try
        {
            ColorView picker = colorDialog.GetVisualDescendants().OfType<ColorView>().Single();
            picker.Color.Should().Be(MediaColor.Parse("#123456"));
            picker.Color = MediaColor.Parse("#abcdef");

            if (escape)
            {
                colorDialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            }
            else
            {
                colorDialog.GetVisualDescendants().OfType<Button>().Single(button => button.IsCancel)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            await WaitUntilAsync(() => !colorDialog.IsVisible);
            accessor.Save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.GetSetting("remote.origin.color").Should().Be("#123456");
            accessor.RemoteColor.Content.Should().BeOfType<Border>()
                .Which.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>()
                .Which.Color.Should().Be(MediaColor.Parse("#123456"));
        }
        finally
        {
            if (colorDialog.IsVisible)
            {
                colorDialog.Close();
            }

            form.Close();
            await RepositoryHistoryManager.Remotes.RemoveRecentAsync(_workingDirectory);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accept")]
    [TestCase("blocked edit")]
    [TestCase("different target")]
    [TestCase("close")]
    [TestCase("blocked second browse")]
    public void FolderBrowserButton_should_block_owner_input_and_keep_the_associated_target(string action)
    {
        GitModule module = CreateRepositoryWithCommit();
        string original = Path.Combine(_workingDirectory, "original");
        string chosen = Path.Combine(_workingDirectory, "chosen");
        module.AddRemote("origin", original).Should().BeEmpty();
        using FormRemotes form = new(CreateCommands(module));
        form.Show();

        GitUI.UserControls.FolderBrowserButton browser =
            form.FindControl<GitUI.UserControls.FolderBrowserButton>("folderBrowserButtonUrl")!;
        Button browse = browser.FindControl<Button>("buttonBrowse")!;
        ComboBox url = form.FindControl<ComboBox>("Url")!;
        ComboBox pushUrl = form.FindControl<ComboBox>("comboBoxPushUrl")!;
        string? originalPushUrl = pushUrl.Text;
        string originalUrl = url.Text!;
        Path.GetFullPath(originalUrl).Should().Be(original);
        int pickerCalls = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialPath =>
        {
            initialPath.Should().Be(original);
            if (++pickerCalls > 1)
            {
                return null;
            }

            switch (action)
            {
                case "blocked edit":
                    form.TypeText(url, "blocked");
                    url.Text.Should().Be(originalUrl);
                    break;
                case "different target":
                    browser.PathShowingControl = pushUrl;
                    break;
                case "close":
                    form.Close();
                    break;
                case "blocked second browse":
                    form.ClickControl(browse);
                    break;
            }

            return chosen;
        });
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(browse);

        pickerCalls.Should().Be(1);
        url.Text.Should().Be(action is "different target" or "close" ? originalUrl : chosen);
        pushUrl.Text.Should().Be(originalPushUrl);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accept")]
    [TestCase("blocked key edit", IncludePlatform = "Win")]
    [TestCase("blocked rename")]
    [TestCase("blocked remote change")]
    [TestCase("close")]
    public async Task FormRemotes_should_block_draft_input_during_SSH_key_selection(string action)
    {
        using AppSettingsTestScope settings = new();
        string previousSshPath = AppSettings.SshPath;
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", _workingDirectory).Should().BeEmpty();
        module.AddRemote("upstream", _workingDirectory).Should().BeEmpty();
        module.SetSetting("remote.origin.puttykeyfile", "original.ppk");
        string keyPath = Path.Combine(_workingDirectory, "chosen.ppk");
        Uri keyUri = new(keyPath);
        IStorageFile keyFile = Substitute.For<IStorageFile>();
        keyFile.Path.Returns(keyUri);
        IStorageProvider storage = Substitute.For<IStorageProvider>();
        storage.TryGetFileFromPathAsync(keyPath).Returns(keyFile);
        Action? beforePickerReply = null;
        int pickerCalls = 0;
        storage.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
        {
            pickerCalls++;
            beforePickerReply?.Invoke();
            return Task.FromResult<IReadOnlyList<IStorageFile>>([keyFile]);
        });
        IGitUICommands commands = CreateCommands(module);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);
        using FormRemotes form = new(commands);
        try
        {
            AppSettings.SshPath = "plink.exe";
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Button browse = form.FindControl<Button>("SshBrowse")!;
            TextBox keyText = form.FindControl<TextBox>("PuttySshKey")!;
            ListBox remotes = form.FindControl<ListBox>("Remotes")!;
            int originalIndex = remotes.SelectedIndex;
            TextBox remoteName = form.GetRemoteTestAccessor().RemoteName;

            beforePickerReply = () =>
            {
                switch (action)
                {
                    case "blocked key edit":
                        form.TypeText(keyText, "manual.ppk");
                        keyText.Text.Should().Be("original.ppk");
                        break;
                    case "blocked rename":
                        form.TypeText(remoteName, "renamed");
                        remoteName.Text.Should().Be("origin");
                        break;
                    case "blocked remote change":
                        form.ClickControl(remotes.ContainerFromIndex(remotes.ItemCount - 1)!);
                        remotes.SelectedIndex.Should().Be(originalIndex);
                        break;
                    case "close":
                        form.Close();
                        break;
                }
            };

            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);

            pickerCalls.Should().Be(1);
            keyText.Text.Should().Be(action == "close" ? "original.ppk" : keyPath);
        }
        finally
        {
            AppSettings.SshPath = previousSshPath;
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormRemotes_should_block_color_reset_and_remote_selection_while_the_picker_is_open(bool reset)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AlwaysShowAdvOpt.Value = true;
        GitModule module = CreateRepositoryWithCommit();
        module.AddRemote("origin", _workingDirectory).Should().BeEmpty();
        module.AddRemote("upstream", _workingDirectory).Should().BeEmpty();
        MediaColor originalColor = MediaColor.Parse("#123456");
        module.SetSetting("remote.origin.color", "#123456");
        using FormRemotes form = new(CreateCommands(module));
        form.Show();
        FormRemotesTestSupport.Accessor accessor = form.GetRemoteTestAccessor();
        ListBox remotes = form.FindControl<ListBox>("Remotes")!;
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();
        int originalIndex = remotes.SelectedIndex;
        accessor.RemoteColor.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => form.OwnedWindows.Any(window => window.IsVisible));
        Window colorDialog = form.OwnedWindows.Single(window => window.IsVisible);
        try
        {
            colorDialog.GetVisualDescendants().OfType<ColorView>().Single().Color = MediaColor.Parse("#abcdef");
            if (reset)
            {
                form.ClickControl(accessor.RemoteColorReset);
                accessor.RemoteColorReset.IsVisible.Should().BeTrue();
            }
            else
            {
                form.ClickControl(remotes.ContainerFromIndex(remotes.ItemCount - 1)!);
                remotes.SelectedIndex.Should().Be(originalIndex);
            }

            accessor.RemoteColor.Content.Should().BeOfType<Border>()
                .Which.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>()
                .Which.Color.Should().Be(originalColor);
            colorDialog.ClickControl(colorDialog.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault));
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token).WaitAsync(deadline.Token);

            accessor.RemoteColor.Content.Should().BeOfType<Border>()
                .Which.Background.Should().BeAssignableTo<Avalonia.Media.ISolidColorBrush>()
                .Which.Color.Should().Be(MediaColor.Parse("#abcdef"));
        }
        finally
        {
            colorDialog.Close();
            form.Close();
        }
    }

    private GitModule CreateRepositoryWithCommit()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "hello\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return module;
    }

    private IGitUICommands CreateCommands(IGitModule module)
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        return commands;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the condition should be met within the timeout");
    }

    /// <summary>Answers yes/no questions with a configurable result, everything else with OK.</summary>
    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult NextYesNoResult { get; set; } = WinFormsShims.DialogResult.Yes;

        public Action? BeforeYesNo { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            if (buttons is WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel)
            {
                BeforeYesNo?.Invoke();
            }

            return buttons switch
            {
                WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel => NextYesNoResult,
                _ => WinFormsShims.DialogResult.OK,
            };
        }
    }
}
