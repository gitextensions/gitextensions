using System.ComponentModel.Design;
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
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
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CloneAndInitTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private StubMessageBoxHost _messageBoxes = null!;
    private bool _closeProcessDialog;
    private bool _cloneInitializeAllSubmodules;

    [SetUp]
    public void SetUp()
    {
        // The clone runs in the process dialog; it must close itself on success.
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        _cloneInitializeAllSubmodules = AppSettings.CloneInitializeAllSubmodules;
        AppSettings.CloneInitializeAllSubmodules.Value = true;
        AppSettings.CloseProcessDialog.Value = true;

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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CloneAndInitTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        AppSettings.CloneInitializeAllSubmodules.Value = _cloneInitializeAllSubmodules;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormInit_should_construct()
    {
        FormInit form = new();

        form.GetTestAccessor().DirectoryCombo.Should().NotBeNull();
        form.FindControl<RadioButton>("Personal")!.IsChecked.Should().BeTrue();
        form.FindControl<RadioButton>("Central")!.IsChecked.Should().NotBeTrue();
        form.FindControl<FolderBrowserButton>("Browse").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void FormInit_should_use_existing_translation_keys_once()
    {
        FormInit form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormInit), "$this", "Text", "Create new repository");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "label1", "Text", "Directory");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "groupBox1", "Text", "Repository type");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "Personal", "Text", "Personal repository");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "Central", "Text", "Central repository, no working directory  (--bare --shared=all)");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "Init", "Text", "Create");
        translation.Received(1).AddTranslationItem(nameof(FormInit), "_initMsgBoxCaption", "Text", "Create new repository");

        AssertDistinctKeys(translation);
    }

    [AvaloniaTest]
    public void FolderBrowserButton_should_use_its_own_translation_key()
    {
        FolderBrowserButton button = new();
        ITranslation translation = Substitute.For<ITranslation>();

        button.AddTranslationItems(translation);

        button.Text.Should().BeEmpty();
        translation.Received(1).AddTranslationItem(nameof(FolderBrowserButton), "buttonBrowse", "Text", "&Browse...");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormInit_should_browse_without_preselecting_the_current_text(bool cancel)
    {
        using FormInit form = new(CreateCommands().Commands, _workingDirectory, gitModuleChanged: null);
        string? selectedPath = cancel ? null : Path.Combine(_workingDirectory, "selected");
        WinFormsShims.IFolderPicker picker = Substitute.For<WinFormsShims.IFolderPicker>();
        picker.PickFolder(form, null).Returns(selectedPath);
        System.Reflection.FieldInfo pickerField = typeof(WinFormsShims.ShimHost).GetField(
            "_folderPicker", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousPicker = pickerField.GetValue(null);
        WinFormsShims.ShimHost.FolderPicker = picker;
        try
        {
            form.Show();
            FolderBrowserButton browse = form.FindControl<FolderBrowserButton>("Browse")!;
            browse.FindControl<Button>("buttonBrowse")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            picker.Received(1).PickFolder(form, null);
            form.GetTestAccessor().DirectoryCombo.Text.Should().Be(selectedPath ?? _workingDirectory);
        }
        finally
        {
            form.Close();
            pickerField.SetValue(null, previousPicker);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("FromBrowse", "accepted")]
    [TestCase("FromBrowse", "blocked edit")]
    [TestCase("FromBrowse", "canceled")]
    [TestCase("FromBrowse", "closed")]
    [TestCase("ToBrowse", "accepted")]
    [TestCase("ToBrowse", "blocked edit")]
    [TestCase("ToBrowse", "canceled")]
    [TestCase("ToBrowse", "closed")]
    public void Clone_folder_picker_should_block_an_edit_and_cancel_when_the_form_closes(string buttonName, string change)
    {
        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        string previousPath = Path.Combine(_workingDirectory, "previous repository");
        string selectedPath = Path.Combine(_workingDirectory, "selected repository");
        ComboBox input = form.FindControl<ComboBox>(buttonName == "FromBrowse" ? "_NO_TRANSLATE_From" : "_NO_TRANSLATE_To")!;
        int requests = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialPath =>
        {
            requests++;
            initialPath.Should().Be(previousPath);
            if (change == "blocked edit")
            {
                form.TypeText(input, "blocked");
                input.Text.Should().Be(previousPath);
            }
            else if (change == "closed")
            {
                form.Close();
            }

            return change == "canceled" ? null : selectedPath;
        });
        form.Show();
        input.Text = previousPath;
        Dispatcher.UIThread.RunJobs();
        form.ClickControl(form.FindControl<Button>(buttonName)!);

        requests.Should().Be(1);
        string expectedPath = change is "closed" or "canceled" ? previousPath : selectedPath;
        input.Text.Should().Be(expectedPath);
        if (change != "closed")
        {
            Dispatcher.UIThread.RunJobs();
            form.GetTestAccessor().Info.Text.Should().Contain(buttonName == "FromBrowse" ? Path.GetFileName(expectedPath) : expectedPath);
        }
    }

    [AvaloniaTest]
    public void FormInit_should_reject_a_relative_directory()
    {
        FormInit form = new(CreateCommands().Commands, dir: "", gitModuleChanged: null);
        form.Show();
        try
        {
            form.GetTestAccessor().DirectoryCombo.Text = "relative/path";
            form.GetTestAccessor().IsRootedDirectoryPath("relative/path").Should().BeFalse();

            form.FindControl<Button>("Init")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            _messageBoxes.Messages.Should().ContainSingle(message => message == "Please choose a directory.");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("ordinary")]
    [TestCase("leading padding")]
    [TestCase("literal trailing space")]
    public async Task FormInit_should_initialize_a_repository(string input)
    {
        bool literalTrailingSpace = input == "literal trailing space";
        if (literalTrailingSpace && OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows normalizes trailing spaces in ordinary directory names.");
        }

        using AppSettingsTestScope settings = new();
        string siblingPath = Path.Combine(_workingDirectory, "new-repo");
        string newRepoPath = literalTrailingSpace ? siblingPath + " " : siblingPath;
        if (literalTrailingSpace)
        {
            Directory.CreateDirectory(siblingPath);
        }

        (IGitUICommands commands, _) = CreateCommands();

        IGitModule? notifiedModule = null;
        string enteredPath = input == "leading padding" ? "  " + newRepoPath : newRepoPath;
        using FormInit form = new(commands, enteredPath, (_, e) => notifiedModule = e.GitModule);
        form.Show();
        try
        {
            form.FindControl<Button>("Init")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible);

            string workingDirectory = newRepoPath.EnsureTrailingPathSeparator();
            Directory.Exists(Path.Combine(newRepoPath, ".git")).Should().BeTrue();
            if (literalTrailingSpace)
            {
                Directory.Exists(Path.Combine(siblingPath, ".git")).Should().BeFalse();
            }

            GitModule initializedModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
            initializedModule.IsValidGitWorkingDir().Should().BeTrue();
            notifiedModule.Should().NotBeNull();
            notifiedModule!.WorkingDir.Should().Be(workingDirectory);
            _messageBoxes.Messages.Should().ContainSingle(message => message.Contains("Initialized empty Git repository"));
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
                .Should().Equal(workingDirectory);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormInit_should_keep_the_destination_available_after_an_initialization_failure(bool gitRejectsDestination)
    {
        using AppSettingsTestScope settings = new();
        string destination = gitRejectsDestination
            ? Path.Combine(_workingDirectory, "new-repository")
            : Path.Combine(_workingDirectory, "blocked-parent", "new-repository");
        string obstacle;
        if (gitRejectsDestination)
        {
            Directory.CreateDirectory(destination);
            obstacle = Path.Combine(destination, ".git");
        }
        else
        {
            obstacle = Path.GetDirectoryName(destination)!;
        }

        const string originalContents = "independent file";
        File.WriteAllText(obstacle, originalContents);
        IGitModule? notified = null;
        using FormInit form = new(CreateCommands().Commands, destination, (_, args) => notified = args.GitModule);
        try
        {
            form.Show();
            Button initialize = form.FindControl<Button>("Init")!;
            initialize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            form.IsVisible.Should().BeTrue();
            form.GetTestAccessor().DirectoryCombo.Text.Should().Be(destination);
            File.ReadAllText(obstacle).Should().Be(originalContents);
            notified.Should().BeNull();
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Should().BeEmpty();
            _messageBoxes.Messages.Should().ContainSingle(message => message.Contains(destination));

            File.Delete(obstacle);
            initialize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !form.IsVisible);

            notified.Should().NotBeNull();
            notified!.IsValidGitWorkingDir().Should().BeTrue();
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
                .Should().Equal(destination.EnsureTrailingPathSeparator());
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("accepted")]
    [TestCase("blocked edit")]
    [TestCase("closed")]
    public void FormInit_should_block_directory_edits_and_cancel_the_picker_when_closed(string outcome)
    {
        string current = Path.Combine(_workingDirectory, "current");
        string selection = Path.Combine(_workingDirectory, "selected");
        using FormInit form = new(CreateCommands().Commands, current, gitModuleChanged: null);
        ComboBox input = form.GetTestAccessor().DirectoryCombo;
        int requests = 0;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(form, initialPath =>
        {
            requests++;
            initialPath.Should().BeNull();
            switch (outcome)
            {
                case "blocked edit":
                    form.TypeText(input, "blocked");
                    input.Text.Should().Be(current);
                    break;
                case "closed":
                    form.Close();
                    break;
            }

            return selection;
        });

        form.Show();
        Dispatcher.UIThread.RunJobs();
        FolderBrowserButton browse = form.FindControl<FolderBrowserButton>("Browse")!;
        form.ClickControl(browse.FindControl<Button>("buttonBrowse")!);

        requests.Should().Be(1);
        input.Text.Should().Be(outcome == "closed" ? current : selection);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormInit_should_only_create_the_approved_repository_during_its_success_message(bool close)
    {
        using AppSettingsTestScope settings = new();
        string approved = Path.Combine(_workingDirectory, "approved");
        string later = Path.Combine(_workingDirectory, "later");
        List<string> activations = [];
        using FormInit form = new(CreateCommands().Commands, approved, (_, args) => activations.Add(args.GitModule.WorkingDir));
        form.Show();
        Button init = form.FindControl<Button>("Init")!;
        int successMessages = 0;
        Control directory = form.GetTestAccessor().DirectoryCombo;
        using IDisposable prompt = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            try
            {
                successMessages++;
                form.TypeText(directory, later);
                form.ClickControl(init);
                form.GetTestAccessor().DirectoryCombo.Text.Should().Be(approved);
                if (close)
                {
                    form.Close();
                }
            }
            finally
            {
                if (dialog.IsVisible)
                {
                    dialog.ClickControl(dialog.GetLogicalDescendants().OfType<Button>().Single());
                }
            }
        });
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        try
        {
            form.ClickControl(init);
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
        }

        Directory.Exists(Path.Combine(approved, ".git")).Should().BeTrue();
        Directory.Exists(later).Should().BeFalse();
        successMessages.Should().Be(1);
        activations.Count.Should().Be(close ? 0 : 1);
        activations.Should().OnlyContain(path => path == approved.EnsureTrailingPathSeparator());
        (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
            .Should().Equal(approved.EnsureTrailingPathSeparator());
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormInit_should_reject_a_drive_relative_directory()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("Drive-relative paths are a Windows path form.");
        }

        using AppSettingsTestScope settings = new();
        const string path = "C:drive-relative";
        using FormInit form = new(CreateCommands().Commands, dir: "", gitModuleChanged: null);
        try
        {
            form.Show();
            form.GetTestAccessor().IsRootedDirectoryPath(path).Should().BeFalse();
            form.GetTestAccessor().DirectoryCombo.Text = path;
            form.FindControl<Button>("Init")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            _messageBoxes.Messages.Should().ContainSingle(message => message == "Please choose a directory.");
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormClone_should_use_the_info_contrast_and_control_text_roles_at_runtime()
    {
        using DialogThemeProbe palette = new();
        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        TextBlock info = form.FindControl<TextBlock>("Info")!;
        TextBox directory = form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!;
        form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text = _workingDirectory;
        directory.Text = "new";
        palette.Check(() => info.Foreground, "GitExtensionsKnownColorControlTextBrush");
        directory.Text = "";
        palette.Check(() => info.Foreground, "GitExtensionsInfoErrorForegroundBrush");
        string occupied = Directory.CreateDirectory(Path.Combine(_workingDirectory, "occupied")).FullName;
        File.WriteAllText(Path.Combine(occupied, "file"), "contents");
        directory.Text = "occupied";
        palette.Check(() => info.Foreground, "GitExtensionsInfoErrorForegroundBrush");
    }

    [AvaloniaTest]
    public void FormClone_should_construct_with_the_default_branch_items()
    {
        FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);

        ComboBox branches = form.FindControl<ComboBox>("_NO_TRANSLATE_Branches")!;
        branches.ItemCount.Should().Be(2, "the default remote-HEAD and no-checkout items are listed");
        branches.SelectedIndex.Should().Be(0, "WinForms selects the first DataSource item by default");
        branches.SelectedItem.Should().Be("(default: remote HEAD)");
        form.FindControl<RadioButton>("PersonalRepository")!.IsChecked.Should().BeTrue();
        form.FindControl<CheckBox>("cbDownloadFullHistory")!.IsChecked.Should().BeTrue();
        form.FindControl<CheckBox>("cbIntializeAllSubmodules")!.IsChecked.Should().BeTrue();
    }

    [AvaloniaTest]
    public void AlsoFilterSubmodules_should_be_enabled_only_when_submodules_and_filter_selected()
    {
        using TranslationTestScope translation = new("");
        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        FormClone.TestAccessor accessor = form.GetTestAccessor();
        ComboBox filter = accessor.PartialCloneFilterComboBox;
        CheckBox alsoFilter = accessor.AlsoFilterSubmodules;
        filter.IsEditable.Should().BeFalse();
        filter.Items.Cast<object?>().Select(item => item?.ToString()).Should().Equal(
            "None (download all objects)", "Blobless (--filter=blob:none)", "Treeless (--filter=tree:0)");
        filter.SelectedIndex.Should().Be(0);
        ToolTip.GetTip(filter).Should().BeOfType<string>().Which.Should().Contain("--filter=blob:none").And.Contain("--filter=tree:0");
        ToolTip.GetTip(alsoFilter).Should().Be("Apply the selected partial clone filter to initialized submodules (--also-filter-submodules).");

        accessor.InitializeAllSubmodules.IsChecked = true;
        accessor.SelectedPartialCloneFilter.Should().Be(PartialCloneFilter.None);
        alsoFilter.IsChecked.Should().BeTrue();
        alsoFilter.IsEnabled.Should().BeFalse();

        filter.SelectedIndex = 1;
        accessor.SelectedPartialCloneFilter.Should().Be(PartialCloneFilter.Blobless);
        alsoFilter.IsEnabled.Should().BeTrue();

        accessor.InitializeAllSubmodules.IsChecked = false;
        alsoFilter.IsEnabled.Should().BeFalse();

        filter.SelectedIndex = 2;
        accessor.SelectedPartialCloneFilter.Should().Be(PartialCloneFilter.Treeless);
        alsoFilter.IsEnabled.Should().BeFalse();

        accessor.InitializeAllSubmodules.IsChecked = true;
        alsoFilter.IsEnabled.Should().BeTrue();

        filter.SelectedIndex = 0;
        accessor.SelectedPartialCloneFilter.Should().Be(PartialCloneFilter.None);
        alsoFilter.IsEnabled.Should().BeFalse();
        alsoFilter.IsChecked.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormClone_should_measure_its_banner_and_content_with_an_enlarged_font()
    {
        WinFormsShims.Font originalFont = AppSettings.Font;
        FormClone? form = null;
        try
        {
            AppSettings.Font = new WinFormsShims.Font("Arial", 18);
            form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
            form.Show();
            Dispatcher.UIThread.RunJobs();

            TextBlock info = form.FindControl<TextBlock>("Info")!;
            info.Bounds.Height.Should().BeGreaterThanOrEqualTo(info.FontSize * 2);
            info.Parent.Should().BeOfType<Border>().Which.BorderThickness.Should().Be(new Avalonia.Thickness(1));
            form.MinHeight.Should().Be(form.MaxHeight);
            form.CanResize.Should().BeTrue();
            foreach (string name in new[] { "Ok", "LoadSSHKey", "FromBrowse", "ToBrowse" })
            {
                Button button = form.FindControl<Button>(name)!;
                button.Measure(Avalonia.Size.Infinity);
                button.GetVisualDescendants().OfType<Border>().Should().ContainSingle(border => border.Name == "PART_NativeButtonChrome");
                if (name is "FromBrowse" or "ToBrowse")
                {
                    button.HorizontalContentAlignment.Should().Be(Avalonia.Layout.HorizontalAlignment.Stretch);
                }

                button.Bounds.Height.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Height - button.Margin.Top - button.Margin.Bottom);
                button.Bounds.Width.Should().BeGreaterThanOrEqualTo(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right);
            }

            Control repositoryType = form.FindControl<Control>("flpnlRepositoryType")!;
            repositoryType.Bounds.Bottom.Should().BeLessThanOrEqualTo(((Control)repositoryType.Parent!).Bounds.Height);

            FormClone.TestAccessor accessor = form.GetTestAccessor();
            Grid table = accessor.CloneOptionsTable;
            ComboBox filter = accessor.PartialCloneFilterComboBox;
            CheckBox alsoFilter = accessor.AlsoFilterSubmodules;
            table.Bounds.Width.Should().BePositive().And.BeLessThanOrEqualTo(accessor.CloneOptions.Bounds.Width);
            table.Bounds.Height.Should().BePositive().And.BeLessThanOrEqualTo(accessor.CloneOptions.Bounds.Height);
            accessor.OptionsPanel.Bounds.Bottom.Should().BeLessThanOrEqualTo(filter.Bounds.Top);
            form.FindControl<Label>("lblPartialCloneFilter")!.Bounds.Right.Should().BeLessThanOrEqualTo(filter.Bounds.Left);
            filter.Bounds.Right.Should().BeLessThanOrEqualTo(table.Bounds.Width);
            filter.Bounds.Bottom.Should().BeLessThanOrEqualTo(alsoFilter.Bounds.Top);
            alsoFilter.Bounds.Left.Should().Be(filter.Bounds.Left);
            alsoFilter.Bounds.Bottom.Should().BeLessThanOrEqualTo(table.Bounds.Height);
            WrapPanel options = accessor.OptionsPanel.Child.Should().BeOfType<WrapPanel>().Which;
            options.Children[0].Bounds.Intersects(options.Children[1].Bounds).Should().BeFalse();
            foreach (Control checkBox in options.Children)
            {
                checkBox.Bounds.Right.Should().BeLessThanOrEqualTo(options.Bounds.Width);
                checkBox.Bounds.Bottom.Should().BeLessThanOrEqualTo(options.Bounds.Height);
            }
        }
        finally
        {
            form?.Close();
            AppSettings.Font = originalFont;
        }
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public void FormClone_should_restore_the_initialize_submodules_preference(bool initializeSubmodules)
    {
        AppSettings.CloneInitializeAllSubmodules.Value = initializeSubmodules;
        FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        try
        {
            form.FindControl<CheckBox>("cbIntializeAllSubmodules")!.IsChecked.Should().Be(initializeSubmodules);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormClone_should_preserve_mnemonics_in_native_labels()
    {
        FormClone form = new();

        form.FindControl<Label>("repositoryLabel")!.Content.Should().Be("Repository to _clone:");
        form.FindControl<Label>("destinationLabel")!.Content.Should().Be("_Destination:");
        form.FindControl<Label>("subdirectoryLabel")!.Content.Should().Be("_Subdirectory to create:");
        form.FindControl<Label>("brachLabel")!.Content.Should().Be("Br_anch:");
        Label filter = form.FindControl<Label>("lblPartialCloneFilter")!;
        filter.Content.Should().Be("Partial clone _filter:");
        filter.Target.Should().BeSameAs(form.GetTestAccessor().PartialCloneFilterComboBox);
    }

    [AvaloniaTest]
    public void FormClone_should_use_existing_translation_keys_once()
    {
        using TranslationTestScope scope = new("");
        using FormClone form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormClone), "$this", "Text", "Clone");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "repositoryLabel", "Text", "Repository to &clone:");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "destinationLabel", "Text", "&Destination:");
        translation.DidNotReceive().AddTranslationItem(nameof(FormClone), "_NO_TRANSLATE_To", Arg.Any<string>(), Arg.Any<string>());
        translation.Received(1).AddTranslationItem(nameof(FormClone), "subdirectoryLabel", "Text", "&Subdirectory to create:");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "brachLabel", "Text", "Br&anch:");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "FromBrowse", "Text", "&Browse");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "ToBrowse", "Text", "B&rowse");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "PersonalRepository", "Text", "&Personal repository");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "CentralRepository", "Text", "P&ublic repository, no working directory  (--bare)");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "cbIntializeAllSubmodules", "Text", "Initialize all submodules");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "cbDownloadFullHistory", "Text", "Download full &history");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "gbxCloneOptions", "Text", "Clone options");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "lblPartialCloneFilter", "Text", "Partial clone &filter:");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "chkAlsoFilterSubmodules", "Text", "Also fil&ter submodules");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "_partialCloneFilterNone", "Text", "None (download all objects)");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "_partialCloneFilterBlobless", "Text", "Blobless (--filter=blob:none)");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "_partialCloneFilterTreeless", "Text", "Treeless (--filter=tree:0)");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "_partialCloneFilterToolTip", "Text", Arg.Is<string>(tip => tip.StartsWith("Create a partial clone by omitting objects until needed.")));
        translation.Received(1).AddTranslationItem(nameof(FormClone), "_alsoFilterSubmodulesToolTip", "Text", "Apply the selected partial clone filter to initialized submodules (--also-filter-submodules).");
        translation.Received(1).AddTranslationItem(nameof(FormClone), "Ok", "Text", "Clone");

        // The WinForms Designer stored this tooltip under the ToolTip component's name.
        translation.Received(1).AddTranslationItem(nameof(FormClone), "cbDownloadFullHistory", "ttHints", Arg.Is<string>(tip => tip.StartsWith("The default Git behavior")));

        AssertDistinctKeys(translation);
    }

    [AvaloniaTest]
    [TestCase(false, null)]
    [TestCase(false, "")]
    [TestCase(false, "Translated history tooltip")]
    [TestCase(true, null)]
    [TestCase(true, "")]
    [TestCase(true, "Translated history tooltip")]
    public void FormClone_should_initialize_and_translate_the_history_tooltip_once(bool useCommands, string? translatedTip)
    {
        const string neutralTip =
            "The default Git behavior is to download all historical revisions.\n" +
            "If you turn this off, we'll only download the latest revision for all branches.\n\n" +
            "Actual command line (if unchecked): --depth 1 --no-single-branch";
        using TranslationTestScope translationScope = new();
        string? currentTranslation = AppSettings.CurrentTranslation;
        AppSettings.CurrentTranslation = "";
        try
        {
            FormClone form = useCommands
                ? new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null)
                : new();
            try
            {
                CheckBox history = form.FindControl<CheckBox>("cbDownloadFullHistory")!;
                ToolTip tooltip = ToolTip.GetTip(history).Should().BeOfType<ToolTip>().Subject;
                tooltip.Name.Should().Be("ttHints");
                tooltip.Content.Should().Be(neutralTip, "the Designer resource exists before any translation runs");
                ITranslation translation = Substitute.For<ITranslation>();
                translation.TranslateItem(nameof(FormClone), "cbDownloadFullHistory", "ttHints", Arg.Any<Func<string?>>())
                    .Returns(translatedTip);

                form.TranslateItems(translation);

                ToolTip.GetTip(history).Should().BeSameAs(tooltip);
                tooltip.Content.Should().Be(string.IsNullOrEmpty(translatedTip) ? neutralTip : translatedTip);
                translation.Received(1).TranslateItem(
                    nameof(FormClone), "cbDownloadFullHistory", "ttHints", Arg.Is<Func<string?>>(getDefault => getDefault() == neutralTip));
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.CurrentTranslation = currentTranslation;
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormClone_should_prefill_the_actual_origin_remote_name(bool hasLowercaseOrigin)
    {
        using AppSettingsTestScope settings = new();
        string sourcePath = CreateSourceRepository();
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), sourcePath);
        module.GitExecutable.RunCommand("remote add Origin https://example.invalid/upper.git").Should().BeTrue();
        module.GitExecutable.RunCommand("remote set-url --push Origin https://example.invalid/upper-push.git").Should().BeTrue();
        module.GitExecutable.RunCommand("remote add alternate https://example.invalid/alternate.git").Should().BeTrue();
        if (hasLowercaseOrigin)
        {
            module.GitExecutable.RunCommand("remote add origin https://example.invalid/lower.git").Should().BeTrue();
        }

        FieldInfo clipboardField = typeof(WinFormsShims.ShimHost).GetField("_clipboard", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousClipboard = clipboardField.GetValue(null);
        try
        {
            WinFormsShims.ShimHost.Clipboard = Substitute.For<WinFormsShims.IClipboard>();
            using FormClone form = new(new GitUICommands(_serviceContainer, module), url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
            form.Show();

            form.GetCloneTestAccessor().Source.Text.Should().Be(hasLowercaseOrigin
                ? "https://example.invalid/lower.git"
                : "https://example.invalid/upper-push.git");
            form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text.Should().Be(_workingDirectory);
        }
        finally
        {
            clipboardField.SetValue(null, previousClipboard);
        }
    }

    [AvaloniaTest]
    [TestCase("German", 9)]
    [TestCase("", 12)]
    public void FormClone_should_leave_room_for_translated_and_enlarged_repository_labels(string language, int fontSize)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new(language);
        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null)
        {
            FontSize = fontSize * 96d / 72,
        };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        foreach (Label label in form.GetTestAccessor().RepositoryFields.Children.OfType<Label>())
        {
            string caption = label.Content.Should().BeOfType<string>().Which;
            if (language == "German" && label.Name == "subdirectoryLabel")
            {
                caption.Should().Contain("Unterverzeichnis");
            }

            TextBlock measured = new()
            {
                Text = AvaloniaTranslationUtils.RemoveAvaloniaMnemonics(caption),
                UseLayoutRounding = label.UseLayoutRounding,
                FontFamily = label.FontFamily,
                FontSize = label.FontSize,
                FontStyle = label.FontStyle,
                FontWeight = label.FontWeight,
            };
            measured.Measure(Size.Infinity);
            label.Bounds.Width.Should().BeGreaterThanOrEqualTo(measured.TextLayout.Width, "{0} must display its full caption", label.Name);
            label.Bounds.Right.Should().BeLessThanOrEqualTo(((Control)label.Target!).Bounds.Left);
        }
    }

    [AvaloniaTest]
    [TestCase("history")]
    [TestCase("clipboard")]
    [TestCase("argument")]
    public async Task FormClone_should_choose_the_source_from_the_argument_clipboard_or_history(string scenario)
    {
        const string recent = "https://example.invalid/recent.git";
        const string copied = "https://example.invalid/copied.git";
        const string given = "https://example.invalid/given.git";
        using AppSettingsTestScope settings = new();
        string destination = Path.Combine(_workingDirectory, "preferred");
        AppSettings.DefaultCloneDestinationPath.Value = destination;
        await RepositoryHistoryManager.Remotes.SaveRecentHistoryAsync([new(recent), new("https://example.invalid/other.git")]);
        using FormClone form = new(CreateCommands().Commands, scenario == "argument" ? given : null, openedFromProtocolHandler: false, gitModuleChanged: null);
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(form);
        WinFormsShims.Clipboard.SetText(scenario == "history" ? string.Empty : $"git clone {copied} and {given}");
        form.Show();
        Dispatcher.UIThread.RunJobs();

        string expected = scenario switch
        {
            "argument" => given,
            "clipboard" => copied,
            _ => recent,
        };
        ComboBox source = form.GetCloneTestAccessor().Source;
        source.Text.Should().Be(expected);
        if (scenario == "history")
        {
            source.SelectedIndex.Should().Be(0);
        }

        form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text.Should().Be(destination);
        form.GetTestAccessor().Info.Text.Should().Contain(Path.Combine(destination, Path.GetFileNameWithoutExtension(expected)));
    }

    [AvaloniaTest]
    public async Task FormClone_and_general_settings_should_keep_distinct_destination_parents_in_history_order()
    {
        using AppSettingsTestScope settings = new();
        string first = Path.Combine(_workingDirectory, "Work");
        string second = Path.Combine(_workingDirectory, "work");
        string one = Directory.CreateDirectory(Path.Combine(first, "one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(second, "two")).FullName;
        string three = Directory.CreateDirectory(Path.Combine(first, "three")).FullName;
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new(one), new(two), new(three), new(Path.Combine(_workingDirectory, "absent"))]);
        IGitUICommands commands = CreateCommands().Commands;
        using GeneralSettingsPage page = new(commands);
        using FormClone form = new(commands, "https://example.invalid/project.git", openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        string[] expected = OperatingSystem.IsWindows() ? [first] : [first, second];
        page.GetTestAccessor().DefaultCloneDestination.Items.Cast<string>().Should().Equal(expected);
        ComboBox destination = form.FindControl<ComboBox>("_NO_TRANSLATE_To")!;
        destination.Items.Cast<string>().Should().Equal(expected);
        destination.SelectedIndex = expected.Length - 1;
        form.GetTestAccessor().Info.Text.Should().Contain(Path.Combine(expected[^1], "project"));
    }

    [AvaloniaTest]
    public async Task FormClone_should_offer_only_directories_and_keep_the_recent_destination_history()
    {
        using AppSettingsTestScope settings = new();
        string first = Directory.CreateDirectory(Path.Combine(_workingDirectory, "project")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(_workingDirectory, "proposal")).FullName;
        File.WriteAllText(Path.Combine(_workingDirectory, "profile.txt"), string.Empty);
        string recent = Directory.CreateDirectory(Path.Combine(_workingDirectory, "recent", "repo")).FullName;
        await RepositoryHistoryManager.Locals.SaveRecentHistoryAsync([new(recent)]);
        using FormClone form = new(CreateCommands().Commands, "https://example.invalid/checkout.git", openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        ComboBox destination = form.FindControl<ComboBox>("_NO_TRANSLATE_To")!;
        TextBox editor = destination.GetVisualDescendants().OfType<TextBox>().Single();
        editor.Focus().Should().BeTrue();
        editor.SelectAll();
        string prefix = Path.Combine(_workingDirectory, "pro");
        form.KeyTextInput(prefix);

        Popup popup = destination.GetLogicalDescendants().OfType<Popup>().Single(item => item.Child is ListBox);
        await WaitUntilAsync(() => popup.IsOpen);
        ListBox suggestions = (ListBox)popup.Child!;
        suggestions.Items.Cast<string>().Should().Equal(first, second);
        destination.Text.Should().Be(first);
        (editor.SelectionStart, editor.SelectionEnd).Should().Be((prefix.Length, first.Length));
        form.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        popup.IsOpen.Should().BeFalse();
        destination.Text.Should().Be(prefix);
        form.IsVisible.Should().BeTrue();

        editor.SelectAll();
        form.KeyTextInput(prefix + "p");
        await WaitUntilAsync(() => popup.IsOpen);
        form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        form.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        popup.IsOpen.Should().BeFalse();
        form.IsVisible.Should().BeTrue();
        destination.Text.Should().Be(second);
        form.GetTestAccessor().Info.Text.Should().Contain(Path.Combine(second, "checkout"));
        destination.Items.Cast<string>().Should().Equal(Path.GetDirectoryName(recent)!);
        editor.IsFocused.Should().BeTrue();

        destination.SelectedIndex = 0;
        Point arrow = destination.TranslatePoint(new Point(destination.Bounds.Width - 8, destination.Bounds.Height / 2), form)!.Value;
        form.MouseMove(arrow);
        form.MouseDown(arrow, MouseButton.Left);
        form.MouseUp(arrow, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        destination.IsDropDownOpen.Should().BeTrue();
        popup.IsOpen.Should().BeFalse();
        destination.SelectedIndex.Should().Be(0);
        destination.Text.Should().Be(Path.GetDirectoryName(recent));
        destination.IsKeyboardFocusWithin.Should().BeTrue();
        destination.IsDropDownOpen = false;
        Dispatcher.UIThread.RunJobs();
        destination.IsKeyboardFocusWithin.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormClone_should_use_an_existing_non_repository_folder_as_the_destination()
    {
        string folder = Directory.CreateDirectory(Path.Join(_workingDirectory, "clone destination")).FullName;
        using FormClone form = new(CreateCommands().Commands, url: folder, openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text.Should().Be(folder);
        form.GetCloneTestAccessor().Source.Text.Should().NotBe(folder);
        Button loadKey = form.FindControl<Button>("LoadSSHKey")!;
        if (!OperatingSystem.IsWindows())
        {
            loadKey.IsVisible.Should().BeFalse();

            // Even a stale click from a visible button must stop before the picker on a system without Plink.
            loadKey.IsVisible = true;
            loadKey.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            form.IsEnabled.Should().BeTrue();
            form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text.Should().Be(folder);
        }
    }

    [AvaloniaTest]
    [TestCase("unavailable", 0)]
    [TestCase("main", 2)]
    public async Task FormClone_should_restore_only_a_listed_branch_and_reset_it_for_a_new_source(string text, int expectedIndex)
    {
        using AppSettingsTestScope settings = new();
        using FormClone form = new(CreateCommands().Commands, CreateSourceRepository(), openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
        ComboBox branches = accessor.Branches;
        string? defaultBranch = branches.Text;
        defaultBranch.Should().NotBeNullOrEmpty();
        branches.Text = text;
        branches.IsDropDownOpen = true;
        await WaitUntilAsync(() => form.Cursor is null && branches.Items.Contains("main"));
        branches.SelectedIndex.Should().Be(expectedIndex);
        branches.Text.Should().Be(expectedIndex == 0 ? defaultBranch : text);

        branches.IsDropDownOpen = false;
        branches.SelectedItem = "main";
        accessor.Source.Text = "https://example.invalid/new.git";
        Dispatcher.UIThread.RunJobs();
        branches.ItemCount.Should().Be(2);
        branches.SelectedIndex.Should().Be(0);
        branches.Text.Should().Be(defaultBranch);
        branches.GetVisualDescendants().OfType<TextBox>().Single().Text.Should().Be(defaultBranch);
    }

    [AvaloniaTest]
    public void FormClone_should_clear_the_default_branch_text_selection_when_the_source_changes()
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox branch = accessor.Branches.GetVisualDescendants().OfType<TextBox>()
                .Single(editor => editor.Name == "PART_EditableTextBox");
            branch.Text.Should().NotBeNullOrEmpty();
            branch.SelectAll();
            branch.SelectionEnd.Should().BeGreaterThan(branch.SelectionStart);

            accessor.Source.Text = "https://example.com/other.git";
            Dispatcher.UIThread.RunJobs();

            branch.SelectionStart.Should().Be(0);
            branch.SelectionEnd.Should().Be(0);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("relative", false)]
    [TestCase("C:drive-relative", true)]
    [TestCase(@"\root-relative", true)]
    public void FormClone_should_report_that_the_destination_must_be_absolute(string destination, bool windowsPath)
    {
        if (windowsPath && !OperatingSystem.IsWindows())
        {
            Assert.Ignore("Drive- and root-relative paths are Windows path forms.");
        }

        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        ComboBox destinationCombo = form.FindControl<ComboBox>("_NO_TRANSLATE_To")!;
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            destinationCombo.SelectedIndex = -1;
            destinationCombo.Text = destination;
            form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!.Text = "checkout";

            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            _messageBoxes.Messages.Should().ContainSingle(message => message == "Destination folder must be an absolute path.");
            form.IsVisible.Should().BeTrue();
            destinationCombo.Text.Should().Be(destination);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormClone_should_extract_urls_like_WinForms()
    {
        FormClone form = new();
        WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();

        accessor.TryExtractUrl("https://github.com/gitextensions/gitextensions.git", out string url).Should().BeTrue();
        url.Should().Be("https://github.com/gitextensions/gitextensions.git");

        accessor.TryExtractUrl("clone https://example.com/repo.git now", out url).Should().BeTrue();
        url.Should().Be("https://example.com/repo.git");

        accessor.TryExtractUrl("no url here", out _).Should().BeFalse();
    }

    [AvaloniaTest]
    public async Task FormClone_should_show_busy_state_and_report_native_branch_loading_errors()
    {
        const string error = "ssh: Could not resolve hostname example.invalid";
        IGitModule module = Substitute.For<IGitModule>();
        module.GetRemoteServerRefs(
                Arg.Any<string>(),
                tags: false,
                branches: true,
                out Arg.Any<string?>(),
                Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                callInfo[3] = error;
                return Array.Empty<IGitRef>();
            });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
        accessor.Source.Text = "ssh://example.invalid/repository.git";

        accessor.LoadBranches();

        form.Cursor.Should().NotBeNull("remote branch discovery should expose the original busy state");
        await WaitUntilAsync(() => _messageBoxes.Messages.Contains(error));
        form.Cursor.Should().BeNull();
        accessor.Branches.ItemCount.Should().Be(2, "an error must leave the default clone choices intact");
    }

    [AvaloniaTest]
    public async Task FormClone_should_discard_a_branch_discovery_error_after_the_source_changes()
    {
        const string originalSource = "ssh://previous.invalid/repository.git";
        const string newSource = "ssh://current.invalid/repository.git";
        const string error = "The server's host key is not cached in the registry";
        IGitModule module = Substitute.For<IGitModule>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        string previousSshPath = AppSettings.SshPath;
        _messageBoxes.ConfirmYes = false;
        AppSettings.SshPath = "plink.exe";
        using FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
            module.GetRemoteServerRefs(originalSource, tags: false, branches: true, out Arg.Any<string?>(), Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        accessor.Branches.IsDropDownOpen = false;
                        accessor.Source.Text = newSource;
                    }, DispatcherPriority.Send);
                    call[3] = error;
                    return Array.Empty<IGitRef>();
                });
            accessor.Source.Text = originalSource;
            accessor.Branches.IsDropDownOpen = true;
            await WaitUntilAsync(() => accessor.Source.Text == newSource && form.Cursor is null);

            _messageBoxes.Confirmations.Should().Be(0);
            _messageBoxes.Messages.Should().NotContain(error);
            accessor.Branches.ItemCount.Should().Be(2);
        }
        finally
        {
            form.Close();
            AppSettings.SshPath = previousSshPath;
        }
    }

    [AvaloniaTest]
    [TestCase(true, false, "plink.exe")]
    [TestCase(true, true, "plink.exe")]
    [TestCase(false, false, "plink.exe")]
    [TestCase(false, true, "plink.exe")]
    [TestCase(true, true, "ssh.exe")]
    [TestCase(false, true, "ssh.exe")]
    public async Task FormClone_should_recover_remote_branch_discovery_only_after_PuTTY_consent(bool hostKey, bool accept, string sshPath)
    {
        const string remote = "ssh://example.invalid/repository.git";
        string error = hostKey
            ? "The server's host key is not cached in the registry"
            : "FATAL ERROR: authentication failed";
        IGitModule module = Substitute.For<IGitModule>();
        IGitRef branch = Substitute.For<IGitRef>();
        branch.LocalName.Returns("main");
        int queries = 0;
        module.GetRemoteServerRefs(remote, tags: false, branches: true, out Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                bool first = Interlocked.Increment(ref queries) == 1;
                call[3] = first ? error : null;
                return first ? Array.Empty<IGitRef>() : new[] { branch };
            });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);

        string previousSshPath = AppSettings.SshPath;
        Func<string, bool> previousConnect = FormRemoteProcess.TestAccessor.ConnectHost;
        List<string> connections = [];
        FormRemoteProcess.TestAccessor.ConnectHost = url =>
        {
            connections.Add(url);
            return true;
        };
        _messageBoxes.ConfirmYes = accept;
        int keyPrompts = 0;
        Window? keyDialog = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormPuttyError)
            {
                keyPrompts++;
                keyDialog = window;
                Dispatcher.UIThread.Post(() =>
                    window.FindControl<Button>(accept ? "Retry" : "Cancel")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            }
        });
        AppSettings.SshPath = sshPath;
        try
        {
            using FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            try
            {
                WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
                accessor.Source.Text = remote;
                accessor.Branches.IsDropDownOpen = true;
                form.Cursor.Should().NotBeNull("the actual branch dropdown starts discovery");
                await WaitUntilAsync(() => _messageBoxes.Messages.Contains(error)
                    || (form.Cursor is null
                        && (hostKey ? _messageBoxes.Confirmations == 1 : keyDialog is { IsVisible: false })
                        && (!accept || accessor.Branches.Items.Contains("main"))));

                bool prompt = OperatingSystem.IsWindows() && sshPath == "plink.exe";
                bool retried = prompt && accept;
                _messageBoxes.Confirmations.Should().Be(prompt && hostKey ? 1 : 0);
                _messageBoxes.Messages.Contains(error).Should().Be(!prompt);
                keyPrompts.Should().Be(prompt && !hostKey ? 1 : 0);
                connections.Should().Equal(retried && hostKey ? [remote] : []);
                Volatile.Read(ref queries).Should().Be(retried ? 2 : 1);
                accessor.Branches.Items.Contains("main").Should().Be(retried);
                accessor.Branches.ItemCount.Should().Be(retried ? 3 : 2);
            }
            finally
            {
                form.Close();
            }
        }
        finally
        {
            AppSettings.SshPath = previousSshPath;
            FormRemoteProcess.TestAccessor.ConnectHost = previousConnect;
        }
    }

    [AvaloniaTest]
    public void FormClone_should_hide_its_taskbar_button_when_another_form_is_open()
    {
        _ = WindowsCloseRequests.GetOpenForms();
        using InitializedTestForm owner = new();
        owner.Show();
        try
        {
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(Substitute.For<IGitModule>());
            using FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
            form.ShowInTaskbar.Should().BeFalse();
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(true, true, false)]
    [TestCase(false, false, false)]
    [TestCase(false, false, true)]
    public async Task FormClone_should_clone_a_local_repository(bool initializeSubmodules, bool showInTaskbar, bool literalTrailingSpace)
    {
        if (literalTrailingSpace && OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows normalizes trailing spaces in ordinary directory names.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        string sourcePath = CreateSourceRepository();
        string destination = Path.Combine(_workingDirectory, "cloned");
        Directory.CreateDirectory(destination);

        (IGitUICommands commands, _) = CreateCommands();

        string? switchedDirectory = null;
        using FormClone form = new(commands, url: null, openedFromProtocolHandler: false,
            gitModuleChanged: (_, e) => switchedDirectory = Path.TrimEndingDirectorySeparator(e.GitModule.WorkingDir))
        {
            ShowInTaskbar = showInTaskbar,
        };
        form.Show();
        string siblingPath = Path.Combine(destination, "source");
        string dirTo = literalTrailingSpace ? siblingPath + " " : siblingPath;
        try
        {
            ComboBox from = form.FindControl<ComboBox>("_NO_TRANSLATE_From")!;
            ComboBox to = form.FindControl<ComboBox>("_NO_TRANSLATE_To")!;
            TextBox newDirectory = form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!;
            TextBlock info = form.FindControl<TextBlock>("Info")!;

            from.Text = sourcePath;
            to.Text = destination;

            WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
            accessor.LoadBranches();
            await WaitUntilAsync(() => accessor.Branches.Items.Cast<object?>().Any(item => Equals(item, "main")));
            form.Cursor.Should().BeNull();

            // Typing the source fills the subdirectory with the repository name.
            newDirectory.Text.Should().Be("source");
            info.Text.Should().Contain(siblingPath).And.Contain("(New directory)");
            if (literalTrailingSpace)
            {
                newDirectory.Text = "source ";
                await WaitUntilAsync(() => info.Text?.Contains(dirTo, StringComparison.Ordinal) == true);
            }

            form.FindControl<CheckBox>("cbIntializeAllSubmodules")!.IsChecked = initializeSubmodules;

            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible);

            string workingDirectory = dirTo.EnsureTrailingPathSeparator();
            GitModule clonedModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
            clonedModule.IsValidGitWorkingDir().Should().BeTrue();
            File.Exists(Path.Combine(dirTo, "readme.txt")).Should().BeTrue("the work tree should be checked out");
            if (literalTrailingSpace)
            {
                Directory.Exists(siblingPath).Should().BeFalse();
            }

            AppSettings.CloneInitializeAllSubmodules.Value.Should().Be(initializeSubmodules);
            _messageBoxes.Confirmations.Should().Be(showInTaskbar ? 0 : 1);
            switchedDirectory.Should().Be(showInTaskbar ? null : dirTo);
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path)
                .Should().Equal(workingDirectory);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1, "blob:none", true, true)]
    [TestCase(2, "tree:0", true, false)]
    [TestCase(2, "tree:0", false, true)]
    public void FormClone_should_pass_the_selected_filter_to_the_remote_process(int filterIndex, string filter, bool initialize, bool alsoFilter)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        string sourcePath = CreateSourceRepository();
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule source = new(executors, sourcePath.EnsureTrailingPathSeparator());
        source.SetSetting("uploadpack.allowFilter", "true");
        using FormClone form = new(CreateCommands().Commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: null);
        form.Show();
        form.FindControl<ComboBox>("_NO_TRANSLATE_From")!.Text = new Uri(sourcePath).AbsoluteUri;
        form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text = _workingDirectory;
        form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!.Text = "filtered";
        FormClone.TestAccessor accessor = form.GetTestAccessor();
        accessor.InitializeAllSubmodules.IsChecked = initialize;
        accessor.PartialCloneFilterComboBox.SelectedIndex = filterIndex;
        accessor.AlsoFilterSubmodules.IsChecked = alsoFilter;
        Dispatcher.UIThread.RunJobs();

        FormRemoteProcess? process = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormRemoteProcess>((dialog, _) => process = dialog);
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) => process?.Close();
        deadline.Start();
        try
        {
            form.ClickControl(form.FindControl<Button>("Ok")!);
        }
        finally
        {
            deadline.Stop();
        }

        string arguments = process?.ProcessArguments ?? throw new AssertionException("The clone process did not open.");
        arguments.Should().Contain($"--filter={filter}");
        arguments.Contains("--recurse-submodules").Should().Be(initialize);
        arguments.Contains("--also-filter-submodules").Should().Be(initialize && alsoFilter);
        form.IsVisible.Should().BeFalse();
        GitModule clone = new(executors, Path.Combine(_workingDirectory, "filtered").EnsureTrailingPathSeparator());
        clone.GetSetting("remote.origin.partialclonefilter").Should().Be(filter);
    }

    [AvaloniaTest]
    [TestCase("exact source")]
    [TestCase("active mail patch")]
    [TestCase("bundle")]
    [TestCase("exact bundle")]
    public async Task FormClone_should_finish_the_selected_local_clone(string scenario)
    {
        bool literalSource = scenario == "exact source";
        bool applyingPatch = scenario == "active mail patch";
        bool literalBundle = scenario == "exact bundle";
        bool cloningBundle = literalBundle || scenario == "bundle";
        if ((literalSource || literalBundle) && OperatingSystem.IsWindows())
        {
            Assert.Ignore("Windows normalizes trailing spaces in ordinary filesystem names.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        string ordinarySource = CreateSourceRepository();
        string repository = scenario switch
        {
            "exact source" => CreateSourceRepository("source ", "from the exact source\n"),
            "exact bundle" => CreateSourceRepository("bundle-source", "from the exact bundle\n"),
            _ => ordinarySource,
        };
        IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule source = new(executors, repository.EnsureTrailingPathSeparator());
        string sourcePath = repository;
        if (cloningBundle)
        {
            string bundlePath = Path.Combine(_workingDirectory, "source.bundle");
            GitModule ordinary = literalBundle ? new GitModule(executors, ordinarySource) : source;
            ordinary.GitExecutable.RunCommand(new GitArgumentBuilder("bundle")
            {
                "create", bundlePath.Quote(), "HEAD", "refs/heads/main",
            }).Should().BeTrue();
            sourcePath = bundlePath;
            if (literalBundle)
            {
                sourcePath += " ";
                source.GitExecutable.RunCommand(new GitArgumentBuilder("bundle")
                {
                    "create", sourcePath.Quote(), "HEAD", "refs/heads/main",
                }).Should().BeTrue();
            }
        }

        if (literalSource)
        {
            source.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "exact-only" }).Should().BeTrue();
        }

        if (applyingPatch)
        {
            File.WriteAllText(Path.Combine(repository, "readme.txt"), "mail patch content\n");
            source.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "mail patch".Quote() }).Should().BeTrue();
            string mail = Path.Combine(_workingDirectory, "mail.patch");
            File.WriteAllText(mail, source.GitExecutable.GetOutput(new GitArgumentBuilder("format-patch") { "--stdout", "-1", "HEAD" }));
            GitModule active = new(executors, _workingDirectory);
            active.Init(bare: false, shared: false);
            active.SetSetting("user.name", "Avalonia Test");
            active.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "conflicting start\n");
            active.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
            active.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "active revision".Quote() }).Should().BeTrue();
            ExecutionResult applied = active.GitExecutable.Execute(new GitArgumentBuilder("am") { "--", mail.Quote() }, throwOnErrorExit: false);
            applied.ExitedSuccessfully.Should().BeFalse();
            active.InTheMiddleOfPatch().Should().BeTrue();
        }

        ObjectId expectedCommit = source.GetCurrentCheckout();
        (IGitUICommands commands, IGitModule activeRepository) = CreateCommands();
        activeRepository.InTheMiddleOfPatch().Should().Be(applyingPatch);
        GitModuleEventArgs? notified = null;
        using FormClone form = new(commands, url: null, openedFromProtocolHandler: false, gitModuleChanged: (_, e) => notified = e)
        {
            ShowInTaskbar = false,
        };
        FormRemoteProcess? progress = null;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<FormRemoteProcess>((dialog, _) =>
        {
            // Avalonia raises WindowOpenedEvent before it assigns the dialog's Owner.
            dialog.Opened += (_, _) =>
            {
                if (ReferenceEquals(dialog.Owner, form))
                {
                    progress = dialog;
                }
            };
        });
        bool deadlineExpired = false;
        string? timedOutOutput = null;
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            deadlineExpired = true;
            timedOutOutput = progress?.GetOutputString();
            progress?.Close();
        };
        try
        {
            form.Show();
            string destination = Path.Combine(_workingDirectory, "destination");
            Directory.CreateDirectory(destination);
            form.FindControl<ComboBox>("_NO_TRANSLATE_From")!.Text = sourcePath;
            form.FindControl<ComboBox>("_NO_TRANSLATE_To")!.Text = destination;
            WorkflowViewTestSupport.CloneAccessor accessor = form.GetCloneTestAccessor();
            accessor.LoadBranches();
            await WaitUntilAsync(() => accessor.Branches.Items.OfType<string>().Contains(literalSource ? "exact-only" : "main"));
            if (cloningBundle)
            {
                accessor.Branches.SelectedItem = "main";
            }

            form.FindControl<TextBox>("_NO_TRANSLATE_NewDirectory")!.Text = "checkout";
            string checkout = Path.Combine(destination, "checkout").EnsureTrailingPathSeparator();
            await WaitUntilAsync(() => form.FindControl<TextBlock>("Info")!.Text?.Contains(Path.TrimEndingDirectorySeparator(checkout), StringComparison.Ordinal) == true);
            deadline.Start();
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            deadline.Stop();
            deadlineExpired.Should().BeFalse("the clone should finish before its timeout. Process output: {0}", timedOutOutput);

            GitModule cloned = new(executors, checkout);
            cloned.GetCurrentCheckout().Should().Be(expectedCommit);
            if (literalBundle)
            {
                ExecutionResult origin = cloned.GitExecutable.Execute(new GitArgumentBuilder("config")
                {
                    "--null", "--local", "--get", "remote.origin.url",
                });
                origin.StandardOutput.Should().Be(sourcePath + "\0");
            }

            form.IsVisible.Should().BeFalse();
            notified.Should().NotBeNull();
            notified!.GitModule.WorkingDir.Should().Be(checkout);
            activeRepository.InTheMiddleOfPatch().Should().Be(applyingPatch);
            (await RepositoryHistoryManager.Locals.LoadRecentHistoryAsync()).Select(repository => repository.Path).Should().Equal(checkout);
            (await RepositoryHistoryManager.Remotes.LoadRecentHistoryAsync()).Select(repository => repository.Path).Should().Equal(sourcePath);
        }
        finally
        {
            deadline.Stop();
            progress?.Close();
            form.Close();
        }
    }

    private string CreateSourceRepository(string directoryName = "source", string contents = "hello\n")
    {
        string sourcePath = Path.Combine(_workingDirectory, directoryName);
        Directory.CreateDirectory(sourcePath);
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), sourcePath.EnsureTrailingPathSeparator());
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(sourcePath, "readme.txt"), contents);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        return sourcePath;
    }

    private (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        IGitExecutorProvider gitExecutorProvider = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule module = new(gitExecutorProvider, _workingDirectory);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        commands.WithWorkingDirectory(Arg.Any<string>()).Returns(call =>
            new GitUICommands(_serviceContainer, new GitModule(gitExecutorProvider, call.Arg<string>())));
        return (commands, module);
    }

    private static void AssertDistinctKeys(ITranslation translation)
    {
        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the condition should be met within the timeout");
    }

    /// <summary>Answers every message box with its default-affirmative result.</summary>
    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];
        public bool ConfirmYes { get; set; } = true;
        public int Confirmations { get; private set; }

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
                Confirmations++;
                return ConfirmYes ? WinFormsShims.DialogResult.Yes : WinFormsShims.DialogResult.No;
            }

            return WinFormsShims.DialogResult.OK;
        }
    }
}
