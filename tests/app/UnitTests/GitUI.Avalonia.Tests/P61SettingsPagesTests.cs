using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions.Execution;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtensions.ParityCapture;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Shells;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class P61SettingsPagesTests
{
    [AvaloniaTest]
    public void FormSettings_should_register_missing_pages_in_the_original_hierarchy_and_order()
    {
        GitUI.ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();

        List<ISettingsPage> pages = accessor.SettingsTreeView.SettingsPages.ToList();
        DetailedSettingsPage detailed = pages.OfType<DetailedSettingsPage>().Single();
        FormBrowseRepoSettingsPage browse = pages.OfType<FormBrowseRepoSettingsPage>().Single();
        CommitDialogSettingsPage commit = pages.OfType<CommitDialogSettingsPage>().Single();
        DiffViewerSettingsPage diff = pages.OfType<DiffViewerSettingsPage>().Single();
        BlameViewerSettingsPage blame = pages.OfType<BlameViewerSettingsPage>().Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem detailedNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is DetailedSettingsPage);
        detailedNode.Tag.Should().BeSameAs(detailed);
        detailedNode.Items.OfType<TreeViewItem>().Select(node => node.Tag).Should().ContainInOrder(
            browse,
            commit,
            diff,
            blame);

        pages.OfType<ShellExtensionSettingsPage>().Count().Should().Be(OperatingSystem.IsWindows() ? 1 : 0);

        form.GotoPage(FormBrowseRepoSettingsPage.GetPageReference());
        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(browse);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Blame_viewer_settings_should_roundtrip_all_values()
    {
        bool[] original =
        [
            AppSettings.IgnoreWhitespaceOnBlame,
            AppSettings.DetectCopyInFileOnBlame,
            AppSettings.DetectCopyInAllOnBlame,
            AppSettings.BlameDisplayAuthorFirst,
            AppSettings.BlameShowAuthor,
            AppSettings.BlameShowAuthorDate,
            AppSettings.BlameShowAuthorTime,
            AppSettings.BlameShowLineNumbers,
            AppSettings.BlameShowOriginalFilePath,
            AppSettings.BlameShowAuthorAvatar,
        ];
        try
        {
            AppSettings.IgnoreWhitespaceOnBlame.Value = true;
            AppSettings.DetectCopyInFileOnBlame.Value = false;
            AppSettings.DetectCopyInAllOnBlame.Value = true;
            AppSettings.BlameDisplayAuthorFirst.Value = false;
            AppSettings.BlameShowAuthor.Value = true;
            AppSettings.BlameShowAuthorDate.Value = false;
            AppSettings.BlameShowAuthorTime.Value = true;
            AppSettings.BlameShowLineNumbers.Value = false;
            AppSettings.BlameShowOriginalFilePath.Value = true;
            AppSettings.BlameShowAuthorAvatar.Value = false;

            BlameViewerSettingsPage page = new();
            page.LoadSettings();
            CheckBox ignoreWhitespace = page.FindControl<CheckBox>("cbIgnoreWhitespace")!;
            GitUI.UserControls.Settings.SettingsCheckBox detectCopyInFile = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("cbDetectMoveAndCopyInThisFile")!;
            GitUI.UserControls.Settings.SettingsCheckBox detectCopyInAll = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("cbDetectMoveAndCopyInAllFiles")!;
            CheckBox displayAuthorFirst = page.FindControl<CheckBox>("cbDisplayAuthorFirst")!;
            CheckBox showAuthor = page.FindControl<CheckBox>("cbShowAuthor")!;
            CheckBox showAuthorDate = page.FindControl<CheckBox>("cbShowAuthorDate")!;
            CheckBox showAuthorTime = page.FindControl<CheckBox>("cbShowAuthorTime")!;
            CheckBox showLineNumbers = page.FindControl<CheckBox>("cbShowLineNumbers")!;
            CheckBox showOriginalFilePath = page.FindControl<CheckBox>("cbShowOriginalFilePath")!;
            CheckBox showAuthorAvatar = page.FindControl<CheckBox>("cbShowAuthorAvatar")!;
            ignoreWhitespace.IsChecked.Should().BeTrue();
            detectCopyInFile.Checked.Should().BeFalse();
            detectCopyInAll.Checked.Should().BeTrue();
            displayAuthorFirst.IsChecked.Should().BeFalse();
            showAuthor.IsChecked.Should().BeTrue();
            showAuthorDate.IsChecked.Should().BeFalse();
            showAuthorTime.IsChecked.Should().BeTrue();
            showLineNumbers.IsChecked.Should().BeFalse();
            showOriginalFilePath.IsChecked.Should().BeTrue();
            showAuthorAvatar.IsChecked.Should().BeFalse();

            ignoreWhitespace.IsChecked = false;
            detectCopyInFile.Checked = true;
            detectCopyInAll.Checked = false;
            displayAuthorFirst.IsChecked = true;
            showAuthor.IsChecked = false;
            showAuthorDate.IsChecked = true;
            showAuthorTime.IsChecked = false;
            showLineNumbers.IsChecked = true;
            showOriginalFilePath.IsChecked = false;
            showAuthorAvatar.IsChecked = true;
            page.SaveSettings();

            AppSettings.IgnoreWhitespaceOnBlame.Value.Should().BeFalse();
            AppSettings.DetectCopyInFileOnBlame.Value.Should().BeTrue();
            AppSettings.DetectCopyInAllOnBlame.Value.Should().BeFalse();
            AppSettings.BlameDisplayAuthorFirst.Value.Should().BeTrue();
            AppSettings.BlameShowAuthor.Value.Should().BeFalse();
            AppSettings.BlameShowAuthorDate.Value.Should().BeTrue();
            AppSettings.BlameShowAuthorTime.Value.Should().BeFalse();
            AppSettings.BlameShowLineNumbers.Value.Should().BeTrue();
            AppSettings.BlameShowOriginalFilePath.Value.Should().BeFalse();
            AppSettings.BlameShowAuthorAvatar.Value.Should().BeTrue();
        }
        finally
        {
            AppSettings.IgnoreWhitespaceOnBlame.Value = original[0];
            AppSettings.DetectCopyInFileOnBlame.Value = original[1];
            AppSettings.DetectCopyInAllOnBlame.Value = original[2];
            AppSettings.BlameDisplayAuthorFirst.Value = original[3];
            AppSettings.BlameShowAuthor.Value = original[4];
            AppSettings.BlameShowAuthorDate.Value = original[5];
            AppSettings.BlameShowAuthorTime.Value = original[6];
            AppSettings.BlameShowLineNumbers.Value = original[7];
            AppSettings.BlameShowOriginalFilePath.Value = original[8];
            AppSettings.BlameShowAuthorAvatar.Value = original[9];
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Commit_dialog_settings_should_roundtrip_all_values()
    {
        bool[] original =
        [
            AppSettings.ShowErrorsWhenStagingFiles,
            AppSettings.EnsureCommitMessageSecondLineEmpty,
            AppSettings.UseFormCommitMessage,
            AppSettings.ShowCommitAndPush,
            AppSettings.ShowResetWorkTreeChanges,
            AppSettings.ShowResetAllChanges,
            AppSettings.ProvideAutocompletion,
            AppSettings.RememberAmendCommitState,
        ];
        int originalPreviousMessages = AppSettings.CommitDialogNumberOfPreviousMessages;
        try
        {
            AppSettings.ShowErrorsWhenStagingFiles.Value = true;
            AppSettings.EnsureCommitMessageSecondLineEmpty.Value = false;
            AppSettings.UseFormCommitMessage.Value = true;
            AppSettings.CommitDialogNumberOfPreviousMessages.Value = 17;
            AppSettings.ShowCommitAndPush.Value = false;
            AppSettings.ShowResetWorkTreeChanges.Value = true;
            AppSettings.ShowResetAllChanges.Value = false;
            AppSettings.ProvideAutocompletion.Value = true;
            AppSettings.RememberAmendCommitState.Value = false;

            CommitDialogSettingsPage page = new();
            page.LoadSettings();
            CommitDialogSettingsPageTestSupport.Accessor accessor = page.GetTestAccessor();
            accessor.ShowErrorsWhenStagingFiles.IsChecked.Should().BeTrue();
            accessor.EnsureSecondLineEmpty.IsChecked.Should().BeFalse();
            accessor.WriteMessageInCommitWindow.IsChecked.Should().BeTrue();
            accessor.PreviousMessages.Value.Should().Be(17);
            accessor.ShowCommitAndPush.IsChecked.Should().BeFalse();
            accessor.ShowResetWorkTreeChanges.IsChecked.Should().BeTrue();
            accessor.ShowResetAllChanges.IsChecked.Should().BeFalse();
            accessor.Autocomplete.IsChecked.Should().BeTrue();
            accessor.RememberAmendState.IsChecked.Should().BeFalse();

            accessor.ShowErrorsWhenStagingFiles.IsChecked = false;
            accessor.EnsureSecondLineEmpty.IsChecked = true;
            accessor.WriteMessageInCommitWindow.IsChecked = false;
            accessor.PreviousMessages.Value = 23;
            accessor.ShowCommitAndPush.IsChecked = true;
            accessor.ShowResetWorkTreeChanges.IsChecked = false;
            accessor.ShowResetAllChanges.IsChecked = true;
            accessor.Autocomplete.IsChecked = false;
            accessor.RememberAmendState.IsChecked = true;
            page.SaveSettings();

            AppSettings.ShowErrorsWhenStagingFiles.Value.Should().BeFalse();
            AppSettings.EnsureCommitMessageSecondLineEmpty.Value.Should().BeTrue();
            AppSettings.UseFormCommitMessage.Value.Should().BeFalse();
            AppSettings.CommitDialogNumberOfPreviousMessages.Value.Should().Be(23);
            AppSettings.ShowCommitAndPush.Value.Should().BeTrue();
            AppSettings.ShowResetWorkTreeChanges.Value.Should().BeFalse();
            AppSettings.ShowResetAllChanges.Value.Should().BeTrue();
            AppSettings.ProvideAutocompletion.Value.Should().BeFalse();
            AppSettings.RememberAmendCommitState.Value.Should().BeTrue();
        }
        finally
        {
            AppSettings.ShowErrorsWhenStagingFiles.Value = original[0];
            AppSettings.EnsureCommitMessageSecondLineEmpty.Value = original[1];
            AppSettings.UseFormCommitMessage.Value = original[2];
            AppSettings.ShowCommitAndPush.Value = original[3];
            AppSettings.ShowResetWorkTreeChanges.Value = original[4];
            AppSettings.ShowResetAllChanges.Value = original[5];
            AppSettings.ProvideAutocompletion.Value = original[6];
            AppSettings.RememberAmendCommitState.Value = original[7];
            AppSettings.CommitDialogNumberOfPreviousMessages.Value = originalPreviousMessages;
        }
    }

    [AvaloniaTest]
    public void Browse_repository_settings_should_align_both_tables_to_the_widest_source_control()
    {
        FormBrowseRepoSettingsPage page = new();
        GitUI.UserControls.Settings.SettingsCheckBox widest = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowGpgInformation")!;
        widest.Text = new string('W', 44);
        Window window = new() { Content = page, Width = 1000, Height = 650 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Grid general = page.FindControl<Grid>("tlpnlGeneral")!;
            Grid tabs = page.FindControl<Grid>("tlpnlTabs")!;
            widest.Measure(Avalonia.Size.Infinity);
            general.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(widest.DesiredSize.Width, 1);
            tabs.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(widest.DesiredSize.Width, 1);
            TextBox filters = page.FindControl<TextBox>("txtSessionRefsFilters")!;
            Grid.GetRow(filters).Should().Be(5);
            filters.Bounds.Height.Should().Be(23);
            filters.Bounds.X.Should().Be(general.ColumnDefinitions[0].ActualWidth + 3);
            filters.Bounds.Right.Should().Be(general.Bounds.Width - 3);
            filters.Bounds.Bottom.Should().BeLessThanOrEqualTo(general.Bounds.Height);
            AssertLabelAlignment("lblDefaultShell", "cboTerminal");
            AssertLabelAlignment("lblSessionRefsFilters", "txtSessionRefsFilters");
            AssertLabelAlignment("lblOutputHistoryDepth", "_NO_TRANSLATE_OutputHistoryDepth");

            void AssertLabelAlignment(string labelName, string editorName)
            {
                TextBlock label = page.FindControl<TextBlock>(labelName)!;
                Control editor = page.FindControl<Control>(editorName)!;
                label.VerticalAlignment.Should().Be(Avalonia.Layout.VerticalAlignment.Center);
                label.Bounds.Center.Y.Should().BeApproximately(editor.Bounds.Center.Y, 1);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Browse_repository_settings_should_tab_through_the_session_filters_before_the_tab_settings()
    {
        using FormBrowseRepoSettingsPage page = new();
        Window window = new() { Content = page, Width = 1000, Height = 650 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            page.FindControl<ComboBox>("cboTerminal")!.Focus().Should().BeTrue();
            string[] order =
            [
                "chkUseBrowseForFileHistory",
                "chkUseDiffViewerForBlame",
                "chkShowFindInCommitFilesGitGrep",
                "chkShowRevisionGridTooltip",
                "txtSessionRefsFilters",
                "chkShowConsoleTab",
                "chkShowGpgInformation",
                "chkShowOutputHistoryAsTab",
                "_NO_TRANSLATE_OutputHistoryDepth",
            ];
            foreach (string name in order)
            {
                window.PressKey(Key.Tab, PhysicalKey.Tab);
                Dispatcher.UIThread.RunJobs();
                Control? focused = window.FocusManager?.GetFocusedElement() as Control;
                page.FindControl<Control>(name)!.IsKeyboardFocusWithin.Should().BeTrue(
                    "Tab should reach {0}, but focus went to {1}",
                    name,
                    string.Join("/", focused?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.Name ?? c.GetType().Name) ?? []));
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Browse_repository_settings_should_save_session_refs_filters_verbatim_and_allow_clearing_them()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ConEmuTerminal.Value = "bash";
        using FormBrowseRepoSettingsPage page = new();
        page.LoadSettings();
        TextBox filters = page.FindControl<TextBox>("txtSessionRefsFilters")!;
        filters.Text.Should().Be(AppSettings.SessionRefsFilters.Value);
        filters.AcceptsReturn.Should().BeFalse();
        filters.TabIndex.Should().Be(7);

        const string CustomFilters = "--exclude=\"refs/agents/**\"  --exclude=refs/sessions/**";
        filters.Text = CustomFilters;
        AppSettings.SessionRefsFilters.Value.Should().NotBe(CustomFilters);
        page.SaveSettings();
        AppSettings.SessionRefsFilters.Value.Should().Be(CustomFilters);

        using FormBrowseRepoSettingsPage reopened = new();
        reopened.LoadSettings();
        TextBox reloaded = reopened.FindControl<TextBox>("txtSessionRefsFilters")!;
        reloaded.Text.Should().Be(CustomFilters);
        reloaded.Clear();
        reopened.SaveSettings();
        AppSettings.SessionRefsFilters.Value.Should().BeEmpty();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Browse_repository_settings_should_roundtrip_all_values_and_panel_visibility()
    {
        using AppSettingsTestScope settings = new();
        bool[] original =
        [
            AppSettings.ShowConEmuTab.Value,
            AppSettings.UseBrowseForFileHistory.Value,
            AppSettings.UseDiffViewerForBlame.Value,
            AppSettings.ShowGpgInformation.Value,
            AppSettings.ShowFindInCommitFilesGitGrep.Value,
            AppSettings.ShowRevisionGridTooltips.Value,
            AppSettings.ShowOutputHistoryAsTab.Value,
            AppSettings.OutputHistoryPanelVisible.Value,
        ];
        int originalDepth = AppSettings.OutputHistoryDepth.Value;
        string originalTerminal = AppSettings.ConEmuTerminal.Value;
        try
        {
            AppSettings.ShowConEmuTab.Value = true;
            AppSettings.UseBrowseForFileHistory.Value = false;
            AppSettings.UseDiffViewerForBlame.Value = true;
            AppSettings.ShowGpgInformation.Value = false;
            AppSettings.ShowFindInCommitFilesGitGrep.Value = true;
            AppSettings.ShowRevisionGridTooltips.Value = false;
            AppSettings.ShowOutputHistoryAsTab.Value = true;
            AppSettings.OutputHistoryDepth.Value = 77;
            AppSettings.ConEmuTerminal.Value = "bash";

            FormBrowseRepoSettingsPage page = new();
            page.LoadSettings();
            GitUI.UserControls.Settings.SettingsCheckBox showConsoleTab = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowConsoleTab")!;
            GitUI.UserControls.Settings.SettingsCheckBox useBrowseForFileHistory = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkUseBrowseForFileHistory")!;
            GitUI.UserControls.Settings.SettingsCheckBox useDiffViewerForBlame = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkUseDiffViewerForBlame")!;
            GitUI.UserControls.Settings.SettingsCheckBox showGpgInformation = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowGpgInformation")!;
            GitUI.UserControls.Settings.SettingsCheckBox showGitGrep = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowFindInCommitFilesGitGrep")!;
            GitUI.UserControls.Settings.SettingsCheckBox showRevisionGridTooltip = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowRevisionGridTooltip")!;
            GitUI.UserControls.Settings.SettingsCheckBox showOutputHistoryAsTab = page.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("chkShowOutputHistoryAsTab")!;
            NumericUpDown outputHistoryDepth = page.FindControl<NumericUpDown>("_NO_TRANSLATE_OutputHistoryDepth")!;
            showConsoleTab.Checked.Should().BeTrue();
            useBrowseForFileHistory.Checked.Should().BeFalse();
            useDiffViewerForBlame.Checked.Should().BeTrue();
            showGpgInformation.Checked.Should().BeFalse();
            showGitGrep.Checked.Should().BeTrue();
            showRevisionGridTooltip.Checked.Should().BeFalse();
            showOutputHistoryAsTab.Checked.Should().BeTrue();
            outputHistoryDepth.Value.Should().Be(77);

            showConsoleTab.Checked = false;
            useBrowseForFileHistory.Checked = true;
            useDiffViewerForBlame.Checked = false;
            showGpgInformation.Checked = true;
            showGitGrep.Checked = false;
            showRevisionGridTooltip.Checked = true;
            showOutputHistoryAsTab.Checked = false;
            outputHistoryDepth.Value = 42;
            page.SaveSettings();

            AppSettings.ShowConEmuTab.Value.Should().BeFalse();
            AppSettings.UseBrowseForFileHistory.Value.Should().BeTrue();
            AppSettings.UseDiffViewerForBlame.Value.Should().BeFalse();
            AppSettings.ShowGpgInformation.Value.Should().BeTrue();
            AppSettings.ShowFindInCommitFilesGitGrep.Value.Should().BeFalse();
            AppSettings.ShowRevisionGridTooltips.Value.Should().BeTrue();
            AppSettings.ShowOutputHistoryAsTab.Value.Should().BeFalse();
            AppSettings.OutputHistoryDepth.Value.Should().Be(42);
            AppSettings.OutputHistoryPanelVisible.Value.Should().BeTrue();
            AppSettings.ConEmuTerminal.Value.Should().Be("bash");
        }
        finally
        {
            AppSettings.ShowConEmuTab.Value = original[0];
            AppSettings.UseBrowseForFileHistory.Value = original[1];
            AppSettings.UseDiffViewerForBlame.Value = original[2];
            AppSettings.ShowGpgInformation.Value = original[3];
            AppSettings.ShowFindInCommitFilesGitGrep.Value = original[4];
            AppSettings.ShowRevisionGridTooltips.Value = original[5];
            AppSettings.ShowOutputHistoryAsTab.Value = original[6];
            AppSettings.OutputHistoryPanelVisible.Value = original[7];
            AppSettings.OutputHistoryDepth.Value = originalDepth;
            AppSettings.ConEmuTerminal.Value = originalTerminal;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Browse_repository_settings_should_use_the_registered_shell_provider_contract()
    {
        using AppSettingsTestScope settings = new();
        string originalTerminal = AppSettings.ConEmuTerminal.Value;
        try
        {
            IShellDescriptor bash = CreateShellDescriptor("bash", hasExecutable: true);
            IShellDescriptor pwsh = CreateShellDescriptor("pwsh", hasExecutable: false);
            IShellProvider shellProvider = Substitute.For<IShellProvider>();
            shellProvider.GetShells().Returns([bash, pwsh]);
            shellProvider.GetShell(Arg.Any<string?>()).Returns(bash);
            IServiceProvider serviceProvider = Substitute.For<IServiceProvider>();
            serviceProvider.GetService(typeof(IShellProvider)).Returns(shellProvider);

            AppSettings.ConEmuTerminal.Value = "pwsh";
            FormBrowseRepoSettingsPage page = new(serviceProvider);
            page.LoadSettings();
            ComboBox terminal = page.FindControl<ComboBox>("cboTerminal")!;

            terminal.Items.Cast<IShellDescriptor>().Should().Equal(bash, pwsh);
            terminal.SelectedItem.Should().BeSameAs(pwsh);
            terminal.SelectedItem = bash;
            page.SaveSettings();
            AppSettings.ConEmuTerminal.Value.Should().Be("bash");
        }
        finally
        {
            AppSettings.ConEmuTerminal.Value = originalTerminal;
        }
    }

    [Test]
    public void Portable_shell_provider_should_preserve_the_original_descriptor_order_and_fallback()
    {
        ShellProvider provider = new();
        IReadOnlyList<IShellDescriptor> shells = provider.GetShells();

        shells.Select(shell => shell.Name).Should().Equal("bash", "cmd", "pwsh", "powershell");
        foreach (IShellDescriptor shell in shells)
        {
            shell.Icon.Should().NotBeNull();
        }

        provider.GetShell("missing").Should().BeSameAs(shells[0]);
        provider.GetShell(null).Should().BeSameAs(shells[0]);
        provider.GetShellCommandLine("cmd").Should().NotBeNullOrWhiteSpace();
        if (OperatingSystem.IsWindows())
        {
            shells[0].ExecutableName.Should().BeOneOf("git-bash.exe", "bash.exe", "sh.exe");
        }
        else
        {
            shells[0].ExecutableName.Should().BeOneOf("bash", "sh");
        }

        shells[2].ExecutableName.Should().Be(OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
    }

    [Test]
    public void Portable_shell_descriptors_should_emit_platform_native_change_directory_commands()
    {
        string path = new DirectoryInfo(Path.GetTempPath()).FullName;
        string bashCommand = new BashShell().GetChangeDirCommand(path);

        bashCommand.Should().StartWith("cd ");
        if (OperatingSystem.IsWindows())
        {
            bashCommand.Should().NotContain(@":\");
            new CmdShell().GetChangeDirCommand(path).Should().StartWith("cd /D ");
        }
        else
        {
            bashCommand.Should().Contain(path);
        }

        new PwshShell().GetChangeDirCommand(path).Should().StartWith("cd ");
        new PowerShellShell().GetChangeDirCommand(path).Should().StartWith("cd ");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Shell_extension_settings_should_roundtrip_three_states_and_preview()
    {
        string originalItems = AppSettings.CascadeShellMenuItems;
        bool originalAlwaysShow = AppSettings.AlwaysShowAllCommands;
        try
        {
            AppSettings.CascadeShellMenuItems = "012012012012012012";
            AppSettings.AlwaysShowAllCommands = true;

            ShellExtensionSettingsPage page = new();
            page.LoadSettings();
            ShellExtensionSettingsPageTestSupport.Accessor accessor = page.GetTestAccessor();
            accessor.MenuEntries.Should().HaveCount(18);
            accessor.MenuEntries[0].IsChecked.Should().BeTrue();
            accessor.MenuEntries[1].IsChecked.Should().BeNull();
            accessor.MenuEntries[2].IsChecked.Should().BeFalse();
            accessor.AlwaysShowAllCommands.IsChecked.Should().BeTrue();
            accessor.Preview.Text.Should().Contain("GitExt Add files...");
            accessor.Preview.Text.Should().Contain("Git Extensions >");

            foreach (CheckBox checkBox in accessor.MenuEntries)
            {
                checkBox.IsChecked = false;
            }

            accessor.MenuEntries[0].IsChecked = null;
            accessor.MenuEntries[1].IsChecked = true;
            accessor.AlwaysShowAllCommands.IsChecked = false;
            page.SaveSettings();

            AppSettings.CascadeShellMenuItems.Should().Be("102222222222222222");
            AppSettings.AlwaysShowAllCommands.Should().BeFalse();
        }
        finally
        {
            AppSettings.CascadeShellMenuItems = originalItems;
            AppSettings.AlwaysShowAllCommands = originalAlwaysShow;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void Shell_extension_checked_list_should_use_the_selected_and_disabled_native_row_caption(bool dark)
    {
        using AppSettingsTestScope settings = new();
        ShellExtensionSettingsPage page = new();
        page.LoadSettings();
        Window window = new()
        {
            Width = 800,
            Height = 580,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Content = page,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            ListBox list = page.FindControl<ListBox>("_NO_TRANSLATE_chlMenuEntries")!;
            list.SelectedIndex = 1;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            CheckBox check = page.GetTestAccessor().MenuEntries[1];
            ContentPresenter caption = check.GetVisualDescendants().OfType<ContentPresenter>()
                .Single(presenter => presenter.Name == "PART_ToggleCaption");
            caption.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(dark ? Colors.Black : Colors.White);
            page.GetTestAccessor().MenuEntries[0].IsChecked = true;
            page.GetTestAccessor().MenuEntries[1].IsChecked = false;
            page.GetTestAccessor().MenuEntries[2].IsChecked = null;
            list.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            Color checkedFill = Color.Parse(dark ? "#60CDFF" : "#005FB8");
            Color disabledFill = Color.Parse(dark ? "#4A4A4A" : "#C3C3C3");
            CheckBox first = page.GetTestAccessor().MenuEntries[0];
            CheckBox mixed = page.GetTestAccessor().MenuEntries[2];
            Indicator(first).Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(checkedFill);
            Glyph(first).Stroke.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(dark ? Colors.Black : Colors.White);
            Indicator(check).Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#242424" : "#F3F3F3"));
            Indicator(check).BorderBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#AAAAAA" : "#626262"));
            Indicator(mixed).Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(disabledFill);
            Glyph(mixed).Stroke.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#969696" : "#FFFFFF"));
            caption.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#969696" : "#6D6D6D"));
            list.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            caption.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(dark ? Colors.Black : Colors.White);
        }
        finally
        {
            window.Close();
        }

        return;

        static Border Indicator(CheckBox item) => item.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_Indicator");

        static Avalonia.Controls.Shapes.Path Glyph(CheckBox item) => item.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(part => part.Name == "PART_CheckGlyph");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Translation_chooser_should_list_English_and_commit_only_an_activated_selection()
    {
        string originalTranslation = AppSettings.Translation;
        try
        {
            AppSettings.Translation.Value = string.Empty;
            using FormChooseTranslation form = new();
            form.Show();
            ListBox translations = form.FindControl<ListBox>("lvTranslations")!;
            List<ListBoxItem> items = translations.Items.OfType<ListBoxItem>().ToList();
            items.Should().NotBeEmpty();
            items[0].Tag.Should().Be("English");
            Grid english = items[0].Content.Should().BeOfType<Grid>().Which;
            english.Width.Should().Be(190);
            english.Height.Should().Be(98);
            Image flag = english.Children.OfType<Border>().Single().Child.Should().BeOfType<Image>().Which;
            flag.Source.Should().NotBeNull();
            flag.Stretch.Should().Be(Avalonia.Media.Stretch.Fill);
            flag.Width.Should().Be(150);
            flag.Height.Should().Be(75);

            ListBoxItem selected = items.First(item => item.Tag is string and not "English");
            translations.SelectedItem = selected;

            AppSettings.Translation.Value.Should().BeEmpty("selecting a WinForms ListView item does not activate it");
            translations.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

            AppSettings.Translation.Value.Should().Be((string)selected.Tag!);
        }
        finally
        {
            AppSettings.Translation.Value = originalTranslation;
        }
    }

    [AvaloniaTest]
    public void Translation_chooser_should_wrap_large_icon_items_in_the_original_three_column_shape()
    {
        using FormChooseTranslation form = new();
        form.Show();
        Dispatcher.UIThread.RunJobs();
        List<ListBoxItem> items = form.FindControl<ListBox>("lvTranslations")!.Items.OfType<ListBoxItem>().Take(4).ToList();
        items.Should().HaveCount(4);

        items[0].Bounds.Size.Should().Be(new Avalonia.Size(190, 119));
        items[0].IsKeyboardFocusWithin.Should().BeTrue();
        ContentPresenter face = items[0].GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
        face.BorderThickness.Should().Be(new Avalonia.Thickness(1));
        face.BorderBrush.Should().NotBeNull();
        items[1].Bounds.Y.Should().Be(items[0].Bounds.Y);
        items[2].Bounds.Y.Should().Be(items[0].Bounds.Y);
        items[3].Bounds.Y.Should().BeGreaterThan(items[0].Bounds.Y);
    }

    [AvaloniaTest]
    public void Settings_pages_should_preserve_native_96_dpi_designer_geometry()
    {
        using AssertionScope scope = new();
        AssertNativeLayout(
            new BlameViewerSettingsPage(),
            341,
            272,
            ("groupBoxBlameSettings", new Avalonia.Rect(11, 11, 319, 97)),
            ("groupBoxDisplayResult", new Avalonia.Rect(11, 114, 319, 197)));
        AssertNativeLayout(
            new CommitDialogSettingsPage(),
            1014,
            950,
            ("groupBoxBehaviour", new Avalonia.Rect(0, 0, 1014, 294)),
            ("tableLayoutPanelBehaviour", new Avalonia.Rect(3, 19, 1008, 272)),
            ("grpAdditionalButtons", new Avalonia.Rect(6, 191, 1002, 97)));
        AssertNativeLayout(
            new FormBrowseRepoSettingsPage(),
            738,
            438,
            ("tlpnlMain", new Avalonia.Rect(8, 8, 722, 422)),
            ("groupBox1", new Avalonia.Rect(11, 11, 716, 184)),
            ("gbTabs", new Avalonia.Rect(11, 201, 716, 136)));
        AssertNativeLayout(
            new ShellExtensionSettingsPage(),
            1502,
            331,
            ("tlpnlMain", new Avalonia.Rect(8, 8, 1486, 315)),
            ("gbExplorerIntegration", new Avalonia.Rect(11, 11, 1480, 63)),
            ("gbCascadingMenu", new Avalonia.Rect(11, 80, 1480, 240)));
        AssertNativeLayout(
            new ShellExtensionSettingsPage(),
            1502,
            593,
            ("tlpnlMain", new Avalonia.Rect(8, 8, 1486, 577)),
            ("gbExplorerIntegration", new Avalonia.Rect(11, 11, 1480, 63)),
            ("gbCascadingMenu", new Avalonia.Rect(11, 80, 1480, 502)));
        AssertNativeLayout(
            new FormChooseTranslation(),
            816,
            578,
            ("label1", new Avalonia.Rect(12, 9, 126, 15)),
            ("label2", new Avalonia.Rect(12, 33, 338, 15)),
            ("lvTranslations", new Avalonia.Rect(12, 51, 776, 476)));
    }

    [AvaloniaTest]
    public void Blame_groups_should_follow_page_edges_and_keep_longest_caption_visible()
    {
        BlameViewerSettingsPage page = new();
        Window window = new() { Content = page, Width = 341, Height = 400 };
        try
        {
            window.Show();
            foreach (double width in new double[] { 341, 700 })
            {
                window.Width = width;
                Dispatcher.UIThread.RunJobs();
                foreach (string name in new[] { "groupBoxBlameSettings", "groupBoxDisplayResult" })
                {
                    Control group = page.FindControl<Control>(name)!;
                    Avalonia.VisualExtensions.TranslatePoint(group, default, page)!.Value.X.Should().Be(11);
                    group.Bounds.Width.Should().Be(width - 22);
                }
            }
        }
        finally
        {
            window.Close();
            (page as IDisposable)?.Dispose();
        }

        using FormSettings form = new();
        form.GetTestAccessor().InitializePages();
        try
        {
            form.Show();
            form.GotoPage(BlameViewerSettingsPage.GetPageReference());
            Dispatcher.UIThread.RunJobs();
            SettingsPageHeader header = (SettingsPageHeader)form.GetTestAccessor().CurrentPage!;
            BlameViewerSettingsPage normalPage = (BlameViewerSettingsPage)header.GetTestAccessor().Page!;
            GitUI.UserControls.Settings.SettingsCheckBox longest = normalPage.FindControl<GitUI.UserControls.Settings.SettingsCheckBox>("cbDetectMoveAndCopyInAllFiles")!;
            TextBlock caption = longest.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == longest.Text);
            caption.Measure(Avalonia.Size.Infinity);
            caption.Bounds.Width.Should().BeGreaterThanOrEqualTo(caption.DesiredSize.Width,
                "the complete original checkbox caption must fit at the normal settings-dialog width");
            Avalonia.Point origin = Avalonia.VisualExtensions.TranslatePoint(caption, default, normalPage)!.Value;
            (origin.X + caption.Bounds.Width).Should().BeLessThanOrEqualTo(normalPage.Bounds.Width - 11);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Standalone_settings_page_capture_should_preserve_source_designer_semantics()
    {
        BlameViewerSettingsPage page = new();
        Window window = new()
        {
            Content = page,
            Width = 341,
            Height = 272,
            SizeToContent = SizeToContent.Manual,
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            CaptureNode root = new AvaloniaControlTreeReader(page, renderScale: 1)
                .ReadPrimary(page, new Avalonia.PixelSize(341, 272))
                .Root;
            CaptureNode group = Flatten(root).Single(node => node.FieldName == "groupBoxBlameSettings");
            CaptureNode table = Flatten(root).Single(node => node.FieldName == "tableLayoutPanelBlameSettings");

            group.Anchor.Should().Equal("Top", "Left", "Right");
            group.Dock.Should().Be("None");
            group.AutoSize.Should().BeTrue();
            group.Colors.Background.Should().Be(root.Colors.Background);
            group.Colors.DisabledBackground.Should().Be(root.Colors.Background);
            group.Colors.Border.Should().BeNull();
            table.Dock.Should().Be("Fill");
            table.AutoSize.Should().BeTrue();
        }
        finally
        {
            window.Close();
            (page as IDisposable)?.Dispose();
        }
    }

    [AvaloniaTest]
    public void Missing_pages_should_preserve_original_translation_keys()
    {
        using TranslationTestScope translationScope = new("");
        ITranslation translation = Substitute.For<ITranslation>();

        BlameViewerSettingsPage blame = new();
        blame.AddTranslationItems(translation);
        CommitDialogSettingsPage commit = new();
        commit.AddTranslationItems(translation);
        FormBrowseRepoSettingsPage browse = new();
        browse.AddTranslationItems(translation);
        ShellExtensionSettingsPage shell = new();
        shell.AddTranslationItems(translation);
        using FormChooseTranslation chooser = new();
        chooser.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(BlameViewerSettingsPage), "groupBoxDisplayResult", "Text", "Display result settings");
        translation.Received(1).AddTranslationItem(
            nameof(CommitDialogSettingsPage), "groupBoxBehaviour", "Text", "Behaviour");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowseRepoSettingsPage), "gbTabs", "Text", "Tabs (restart required)");
        translation.Received(1).AddTranslationItem(
            nameof(FormBrowseRepoSettingsPage), "lblSessionRefsFilters", "Text", "Agentic session refs filters:");
        translation.Received(1).AddTranslationItem(
            nameof(ShellExtensionSettingsPage), "RegisterButton", "Text", "&Enable shell extension");
        translation.Received(1).AddTranslationItem(
            nameof(FormChooseTranslation), "label1", "Text", "Choose your language");
    }

    [AvaloniaTest]
    public void Auto_layout_should_materialize_and_load_the_shared_setting_as_native_Avalonia_controls()
    {
        BoolSetting setting = new("P61AutoLayout", "Enabled", defaultValue: false);
        TestAutoLayoutPage page = new();
        TestSettingControlBinding binding = new(setting);
        page.AddSettingControl(binding);

        ScrollViewer scrollViewer = page.Content.Should().BeOfType<ScrollViewer>().Subject;
        scrollViewer.HorizontalScrollBarVisibility.Should().Be(ScrollBarVisibility.Auto);
        scrollViewer.VerticalScrollBarVisibility.Should().Be(ScrollBarVisibility.Auto);
        Grid grid = scrollViewer.Content.Should().BeOfType<Grid>().Subject;
        grid.ColumnDefinitions.Should().HaveCount(3);
        grid.ColumnSpacing.Should().Be(0);
        grid.RowSpacing.Should().Be(0);
        grid.Children.OfType<TextBlock>().Should().ContainSingle().Which.Text.Should().Be("Enabled");
        CheckBox checkBox = grid.Children.OfType<CheckBox>().Single();
        checkBox.Margin.Should().Be(new Avalonia.Thickness(3));

        page.LoadSettings();
        checkBox.IsThreeState.Should().BeTrue();
        checkBox.IsChecked.Should().BeNull("the global source has no explicit value for the test setting");
        binding.LoadCount.Should().Be(1, "AutoLayout must use the supplied binding instance");
        ((ISettingsLayout)page).Invoking(layout => layout.GetControl()).Should().Throw<NotImplementedException>();
    }

    private static void AssertNativeLayout(
        Control view,
        double width,
        double height,
        params (string Name, Avalonia.Rect Bounds)[] expectedControls)
    {
        Window window = view as Window ?? new Window { Content = view };
        window.Width = width;
        window.Height = height;
        window.SizeToContent = SizeToContent.Manual;
        try
        {
            window.Show();
            window.Width = width;
            window.Height = height;
            Dispatcher.UIThread.RunJobs();

            foreach ((string name, Avalonia.Rect expectedBounds) in expectedControls)
            {
                Control control = view.FindControl<Control>(name)
                    ?? throw new InvalidOperationException($"The native-layout control '{name}' was not created.");
                Avalonia.Point origin = Avalonia.VisualExtensions.TranslatePoint(control, default, view)
                    ?? throw new InvalidOperationException($"The native-layout control '{name}' is detached from its page.");
                Avalonia.Rect expected = expectedBounds;
                if (view is FormChooseTranslation && control is TextBlock caption)
                {
                    // Both Designer labels are AutoSize. Retain their 96-DPI widths as minima and
                    // require exactly the measured width when the platform font needs more space.
                    caption.MinWidth.Should().Be(expectedBounds.Width);
                    caption.Width.Should().Be(double.NaN);
                    caption.Measure(Avalonia.Size.Infinity);
                    expected = expectedBounds.WithWidth(caption.DesiredSize.Width);
                }

                new Avalonia.Rect(origin, control.Bounds.Size).Should().Be(
                    expected,
                    $"{name} must retain the WinForms 96-DPI Designer bounds");
            }
        }
        finally
        {
            window.Close();
            if (!ReferenceEquals(window, view))
            {
                (view as IDisposable)?.Dispose();
            }
        }
    }

    private static IEnumerable<CaptureNode> Flatten(CaptureNode node)
    {
        yield return node;
        foreach (CaptureNode child in node.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }

    private sealed class TestAutoLayoutPage : AutoLayoutSettingsPage
    {
        internal TestAutoLayoutPage()
            : base(EmptyServiceProvider.Instance)
        {
        }
    }

    private static IShellDescriptor CreateShellDescriptor(string name, bool hasExecutable)
        => new TestShellDescriptor(name, hasExecutable);

    private sealed class TestShellDescriptor(string name, bool hasExecutable) : IShellDescriptor
    {
        public string? ExecutableCommandLine => null;
        public string ExecutableName => name;
        public string? ExecutablePath => hasExecutable ? name : null;
        public bool HasExecutable => hasExecutable;
        public Avalonia.Media.IImage Icon => null!;
        public string Name => name;
        public string GetChangeDirCommand(string path) => string.Empty;
        public override string ToString() => Name;
    }

    private sealed class TestSettingControlBinding(BoolSetting setting) : ISettingControlBinding
    {
        private readonly GitExtensions.Shims.WinForms.CheckBox _control = new();

        internal int LoadCount { get; private set; }

        public GitExtensions.Shims.WinForms.Control GetControl() => _control;

        public void LoadSetting(SettingsSource settings)
        {
            LoadCount++;
            _control.CheckState = GitExtensions.Shims.WinForms.CheckState.Indeterminate;
        }

        public void SaveSetting(SettingsSource settings)
        {
        }

        public string Caption() => setting.Caption;

        public ISetting GetSetting() => setting;
    }
}
