using System.ComponentModel.Design;
using System.Data;
using System.Reflection;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Plugins;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.ScriptsEngine;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using SkiaSharp;
using SourceDataGridView = GitUI.Compat.WinFormsControls.DataGridView;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FormPushTests
{
    private const string LocalBranch = "feature/filter-local";
    private const string PushColumn = "PushColumn";
    private const string RemoteBranch = "archive/filter-remote";
    private const string RemoteColumn = "Remote";

    private ServiceContainer _serviceContainer = null!;
    private string _bareRemoteDirectory = null!;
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
        WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost { Result = WinFormsShims.DialogResult.Yes };

        string testId = Guid.NewGuid().ToString("N");
        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PushTests-{testId}");
        _bareRemoteDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PushTests-{testId}.git");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
        if (Directory.Exists(_bareRemoteDirectory))
        {
            TestDirectory.Delete(_bareRemoteDirectory);
        }
    }

    [AvaloniaTest]
    public void FormPush_should_construct_and_use_existing_translation_keys()
    {
        FormPush form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.FindControl<ComboBox>("PushDestination")!.Text = "https://example.invalid/repository.git";
        form.FindControl<ComboBox>("_NO_TRANSLATE_Branch")!.Text = "main";
        form.FindControl<ComboBox>("RemoteBranch")!.Text = "main";
        form.FindControl<ComboBox>("TagComboBox")!.Text = "v1.0";
        form.FindControl<ComboBox>("RecursiveSubmodules")!.SelectedIndex = 1;
        SourceDataGridView branchGrid = form.FindControl<SourceDataGridView>("BranchGrid")!;
        branchGrid.Columns.Should().HaveCount(6);
        branchGrid.Columns.Select(column => column.Name).Should().Equal(
            "LocalColumn",
            "RemoteColumn",
            "NewColumn",
            "PushColumn",
            "ForceColumn",
            "DeleteColumn");

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormPush), "$this", "Text", "Push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "groupBox2", "Text", "Push to");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "labelFrom", "Text", "&Branch to push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "labelTo", "Text", "&to");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "ckForceWithLease", "Text", "&Force with lease");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "AddRemote", "Text", "&Manage remotes");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "LoadSSHKey", "Text", "&Load SSH key");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "BranchTab", "Text", "Push branches");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "TagTab", "Text", "Push tags");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "MultipleBranchTab", "Text", "Push multiple branches");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "lblBranchFilter", "Text", "F&ilter branches:");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "ForcePushBranches", "Text", "F&orce push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "ForcePushTags", "Text", "&Force push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "ReplaceTrackingReference", "Text", "R&eplace tracking reference");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "_createPullRequestCB", "Text", "&Create pull request after push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "RecursiveSubmodules", "Item2", "On-demand");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "LocalColumn", "HeaderText", "Local Branch");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "DeleteColumn", "HeaderText", "Delete Remote Branch");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "PushToRemote", "toolTip1", "Remote repository to push to");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "BranchTab", "ToolTipText", "Push branches and commits to remote repository.");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "folderBrowserButton1", "Text", "Bro&wse...");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "_forceWithLeaseTooltips", "Text", Arg.Any<string>());
        translation.Received(1).AddTranslationItem(nameof(FormPush), "_noCurrentBranch", "Text", "No branch is selected, cannot push.");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "_pushCaption", "Text", "Push");
        translation.Received(1).AddTranslationItem(nameof(FormPush), "_pushToCaption", "Text", "Push to {0}");
        foreach (string runtimeField in new[] { "PushDestination", "_NO_TRANSLATE_Branch", "RemoteBranch", "TagComboBox", "RecursiveSubmodules" })
        {
            translation.DidNotReceive().AddTranslationItem(nameof(FormPush), runtimeField, "Text", Arg.Any<string>());
        }

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each field must be routed through exactly one translation path");
        form.FindControl<HyperlinkButton>("ShowOptions")!.IsVisible.Should().BeTrue();
        form.FindControl<Border>("PushOptionsPanel")!.IsVisible.Should().BeFalse(
            "the original Designer starts with the advanced options collapsed");
        form.Close();
    }

    [AvaloniaTest]
    [TestCase("Push")]
    [TestCase("Force")]
    public void BranchFilter_should_find_local_and_remote_branches_and_preserve_checked_actions(string actionColumn)
    {
        const string localColumn = "Local";
        const string deleteColumn = "Delete";

        GitModule module = CreateRepositoryAndRemote();
        CreateTestBranches(module);
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            FormPush.TestAccessor accessor = form.GetTestAccessor();
            accessor.SelectMultipleBranchTab();
            Dispatcher.UIThread.RunJobs();
            SourceDataGridView grid = accessor.BranchGrid;
            int unfilteredCount = grid.Items.Count;
            accessor.BranchFilter.IsFocused.Should().BeTrue();

            SetFilter("TER-lo");
            accessor.BranchFilterLabel.IsEffectivelyVisible.Should().BeTrue();
            ControlAutomationPeer.CreatePeerForElement(accessor.BranchFilter)!.GetName().Should()
                .Be(((string)accessor.BranchFilterLabel.Content!).Replace("_", string.Empty));
            DataRow local = grid.Items.Cast<DataRow>().Should().ContainSingle().Which;
            local[localColumn].Should().Be(LocalBranch);
            CheckAction(actionColumn);

            SetFilter("TER-re");
            DataRow remote = grid.Items.Cast<DataRow>().Should().ContainSingle().Which;
            remote[RemoteColumn].Should().Be(RemoteBranch);
            CheckAction(deleteColumn);

            SetFilter("no-such-branch");
            grid.Items.Should().BeEmpty();

            accessor.BranchFilter.Clear();
            Dispatcher.UIThread.RunJobs();
            grid.Items.Should().HaveCount(unfilteredCount);
            grid.Items.Cast<DataRow>().Single(row => Equals(row[localColumn], LocalBranch))[actionColumn].Should().Be(true);
            DataRow clearedRemote = grid.Items.Cast<DataRow>().Single(row => Equals(row[RemoteColumn], RemoteBranch));
            clearedRemote[deleteColumn].Should().Be(true);
            clearedRemote.IsNull(localColumn).Should().BeTrue();

            void CheckAction(string column)
            {
                grid.UpdateLayout();
                grid.GetVisualDescendants().OfType<CheckBox>()
                    .Single(checkBox => Equals(checkBox.Tag, column)).IsChecked = true;
            }

            void SetFilter(string filter)
            {
                accessor.BranchFilter.Text = filter;
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void BranchGrid_should_draw_row_and_column_separators_through_remote_only_actions()
    {
        GitModule module = CreateRepositoryAndRemote();
        CreateTestBranches(module);
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            FormPush.TestAccessor accessor = form.GetTestAccessor();
            accessor.SelectMultipleBranchTab();
            SourceDataGridView grid = accessor.BranchGrid;
            DataRow remoteOnly = grid.Items.Cast<DataRow>().Single(row => Equals(row[RemoteColumn], RemoteBranch));
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            grid.ScrollIntoView(remoteOnly);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            using Bitmap frame = form.CaptureRenderedFrame()!;
            using MemoryStream stream = new();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            stream.Position = 0;
            using SKBitmap pixels = SKBitmap.Decode(stream);

            Grid row = grid.GetVisualDescendants().OfType<Grid>().Single(item => ReferenceEquals(item.DataContext, remoteOnly) && item.ColumnDefinitions.Count == 6);
            Border rowBorder = row.GetVisualParent<Border>()!;
            double left = row.ColumnDefinitions.Take(3).Sum(column => column.ActualWidth);
            Rect cell = new(row.TranslatePoint(new Point(left, 0), form)!.Value,
                new Size(row.ColumnDefinitions[3].ActualWidth, rowBorder.Bounds.Height));
            Rect viewport = new(grid.TranslatePoint(default, form)!.Value, grid.Bounds.Size);
            viewport.Intersect(cell).Size.Should().Be(cell.Size, $"both edges of {PushColumn} must be in view");

            int middleX = (int)cell.Center.X;
            int middleY = (int)cell.Center.Y;
            SKColor interior = pixels.GetPixel(middleX, middleY);
            pixels.GetPixel((int)cell.Right - 1, middleY).Should().NotBe(interior, "the column separator must remain visible");
            pixels.GetPixel(middleX, (int)cell.Bottom - 1).Should().NotBe(interior, "the row separator must remain visible");
        }
        finally
        {
            form.Close();
        }
    }

    private static void CreateTestBranches(GitModule module)
    {
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { LocalBranch });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { $"refs/remotes/origin/{RemoteBranch}", "HEAD" });
    }

    [AvaloniaTest]
    public void FormPush_should_hide_PuTTY_key_loading_until_a_remote_is_selected()
    {
        FormPush form = new();

        Button loadSshKey = form.FindControl<Button>("LoadSSHKey")
            ?? throw new InvalidOperationException("The source LoadSSHKey action was not created.");
        loadSshKey.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormPush_should_show_the_current_branch_selected_remote_and_force_with_lease()
    {
        GitModule module = CreateRepositoryAndRemote();
        module.SetSetting("remote.origin.puttykeyfile", "C:\\keys\\origin.ppk");
        FormPush form = new(new GitUICommands(_serviceContainer, module));

        form.Show();
        try
        {
            ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")
                ?? throw new InvalidOperationException("Remote selector was not created.");
            ComboBox branch = form.FindControl<ComboBox>("_NO_TRANSLATE_Branch")
                ?? throw new InvalidOperationException("Branch field was not created.");
            ComboBox remoteBranch = form.FindControl<ComboBox>("RemoteBranch")
                ?? throw new InvalidOperationException("Remote branch field was not created.");
            CheckBox forceWithLease = form.FindControl<CheckBox>("ckForceWithLease")
                ?? throw new InvalidOperationException("Force-with-lease checkbox was not created.");
            CheckBox createPullRequest = form.FindControl<CheckBox>("_createPullRequestCB")
                ?? throw new InvalidOperationException("The create-pull-request checkbox was not created.");
            Button push = form.FindControl<Button>("Push")
                ?? throw new InvalidOperationException("Push button was not created.");
            Button loadSshKey = form.FindControl<Button>("LoadSSHKey")
                ?? throw new InvalidOperationException("The source LoadSSHKey action was not created.");
            Label labelFrom = form.FindControl<Label>("labelFrom")
                ?? throw new InvalidOperationException("Branch label was not created.");
            Label labelTo = form.FindControl<Label>("labelTo")
                ?? throw new InvalidOperationException("Remote-branch label was not created.");

            remotes.SelectedItem.Should().Be("origin");
            labelFrom.Content.Should().Be("_Branch to push");
            labelTo.Content.Should().Be("_to");
            (branch.SelectedItem as string ?? branch.Text).Should().Be(module.GetSelectedBranch());
            remoteBranch.Text.Should().Be(branch.Text);
            push.IsEnabled.Should().BeTrue();
            loadSshKey.IsVisible.Should().Be(OperatingSystem.IsWindows());
            forceWithLease.IsChecked.Should().BeFalse();
            createPullRequest.IsEnabled.Should().BeFalse("the configured local remote is not hosted by Azure DevOps");

            form.CheckForceWithLease();

            forceWithLease.IsChecked.Should().BeTrue();
            using IDisposable? initialFrame = form.CaptureRenderedFrame();
            initialFrame.Should().NotBeNull();
            Image pushImage = push.GetVisualDescendants().OfType<Image>().Single();
            AccessText pushCaption = push.GetVisualDescendants().OfType<AccessText>().Single();
            pushImage.TranslatePoint(default, push)!.Value.X.Should().BeLessThan(8);
            (pushCaption.TranslatePoint(default, push)!.Value.X + (pushCaption.Bounds.Width / 2))
                .Should().BeApproximately(push.Bounds.Width / 2, 1);

            Control groupBox2 = form.FindControl<Control>("groupBox2")!;
            TabControl tabs = form.FindControl<TabControl>("TabControlTagBranch")!;
            Control branchTab = form.FindControl<Control>("BranchTab")!;
            Control branchLayout = form.FindControl<Control>("tableLayoutPanel1")!;
            Label branchDestinationLabel = form.FindControl<Label>("labelTo")!;
            ComboBox remoteBranchControl = form.FindControl<ComboBox>("RemoteBranch")!;
            Control pull = form.FindControl<Control>("Pull")!;

            groupBox2.Should().BeOfType<GitUI.Compat.WinFormsControls.GroupBox>();
            groupBox2.Bounds.Size.Should().Be(new Avalonia.Size(556, 80));
            groupBox2.Margin.Should().Be(new Avalonia.Thickness(0, 0, 4, 0));
            tabs.Classes.Should().Contain("gitextensions-native-tabs");
            tabs.Margin.Should().Be(new Avalonia.Thickness(0, 6));
            branchTab.Should().BeOfType<GitUI.Compat.WinFormsControls.TabPage>();
            ToolTip.GetTip(branchTab).Should().Be("Push branches and commits to remote repository.");
            branchLayout.Bounds.Width.Should().BeApproximately(417, 1);
            branchLayout.Bounds.Height.Should().Be(23);
            branchDestinationLabel.Bounds.Y.Should().Be(3);
            remoteBranchControl.Bounds.Width.Should().BeApproximately(branch.Bounds.Width, 1);
            pull.Bounds.Size.Should().Be(new Avalonia.Size(101, 25));
            pull.GetVisualDescendants().OfType<Image>().Should().BeEmpty();
            TextBlock pullCaption = pull.GetVisualDescendants().OfType<TextBlock>().Single();
            double center = pullCaption.TranslatePoint(default, pull)!.Value.X + (pullCaption.Bounds.Width / 2);
            center.Should().BeApproximately(pull.Bounds.Width / 2, 1);
            groupBox2.GetVisualDescendants().OfType<Border>().Should().Contain(border =>
                border.Margin == new Thickness(0, 8, 0, 0) && border.BorderThickness == new Thickness(1, 0, 1, 1));

            ComboBox url = form.FindControl<ComboBox>("PushDestination")!;
            Button manageRemotes = form.FindControl<Button>("AddRemote")!;
            double oldGroupWidth = groupBox2.Bounds.Width;
            double oldRemoteWidth = remotes.Bounds.Width;
            double oldUrlWidth = url.Bounds.Width;
            double oldBranchWidth = branch.Bounds.Width;
            double oldRemoteBranchWidth = remoteBranchControl.Bounds.Width;
            double oldManagePosition = manageRemotes.TranslatePoint(default, form)!.Value.X;
            form.Width += 120;
            using IDisposable? frame = form.CaptureRenderedFrame();
            groupBox2.Bounds.Width.Should().BeApproximately(oldGroupWidth + 120, 1);
            remotes.Bounds.Width.Should().BeApproximately(oldRemoteWidth + 120, 1);
            url.Bounds.Width.Should().BeApproximately(oldUrlWidth + 120, 1);
            branch.Bounds.Width.Should().BeApproximately(oldBranchWidth + 60, 1);
            remoteBranchControl.Bounds.Width.Should().BeApproximately(oldRemoteBranchWidth + 60, 1);
            manageRemotes.TranslatePoint(default, form)!.Value.X.Should().BeApproximately(oldManagePosition + 120, 1);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_transfer_focus_to_the_selected_url_option()
    {
        GitModule module = CreateRepositoryAndRemote();
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
            RadioButton pushToUrl = form.FindControl<RadioButton>("PushToUrl")!;
            GitUI.UserControls.FolderBrowserButton browser = form.FindControl<GitUI.UserControls.FolderBrowserButton>("folderBrowserButton1")!;
            IconButton browse = browser.FindControl<IconButton>("buttonBrowse")!;
            Dispatcher.UIThread.RunJobs();
            Image image = browse.GetVisualDescendants().OfType<Image>().Single();
            browse.IsEffectivelyEnabled.Should().BeFalse();
            image.Source.Should().NotBeSameAs(browse.Icon);
            remotes.Focus(NavigationMethod.Tab).Should().BeTrue();

            pushToUrl.IsChecked = true;
            Dispatcher.UIThread.RunJobs();

            pushToUrl.IsKeyboardFocusWithin.Should().BeTrue();
            browse.IsEffectivelyEnabled.Should().BeTrue();
            image.Source.Should().BeSameAs(browse.Icon);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_validate_an_empty_destination_when_the_user_clicks_Push()
    {
        GitModule module = CreateRepositoryAndRemote();
        StubMessageBoxHost messages = new();
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            RadioButton pushToUrl = form.FindControl<RadioButton>("PushToUrl")!;
            Click(pushToUrl);
            pushToUrl.IsChecked.Should().BeTrue();

            ComboBox destination = form.FindControl<ComboBox>("PushDestination")!;
            TextBox editor = destination.GetVisualDescendants().OfType<TextBox>()
                .Single(part => part.Name == "PART_EditableTextBox");
            Click(editor);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.PressKey(Key.Back, PhysicalKey.Backspace);
            destination.Text.Should().BeNullOrEmpty();

            Button push = form.FindControl<Button>("Push")!;
            Click(push);

            messages.Messages.Should().Contain("Please select a destination directory");
        }
        finally
        {
            form.Close();
        }

        void Click(Control control)
        {
            using IDisposable? frame = form.CaptureRenderedFrame();
            Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, form)!.Value;
            Visual hit = form.InputHitTest(point).Should().BeAssignableTo<Visual>().Subject;
            hit.GetSelfAndVisualAncestors().Should().Contain(control);
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);
        }
    }

    [AvaloniaTest]
    [TestCase("https://example@dev.azure.com/example/Project/_git/Repository", "feature/test #1",
        "https://dev.azure.com/example/Project/_git/Repository/pullrequestcreate?sourceRef=feature%2Ftest%20%231")]
    [TestCase("git@ssh.dev.azure.com:v3/example/Project/Repository", "main",
        "https://dev.azure.com/example/Project/_git/Repository/pullrequestcreate?sourceRef=main")]
    [TestCase("https://github.com/example/repository.git", "main", null)]
    public void FormPush_should_route_the_Azure_DevOps_pull_request_fallback(string remoteUrl, string branch, string? expectedUrl)
    {
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "set-url", "origin", remoteUrl });
        if (expectedUrl is null)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("remote")
            {
                "add", "azure", "https://example@dev.azure.com/example/Project/_git/Repository",
            });
        }

        module.InvalidateGitSettings();
        TestConsoleCommandRecorder recorder = TestConsoleCommandRecorder.Install(_serviceContainer);
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        bool dontConfirmNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool dontConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        using FormPush form = new(new GitUICommands(_serviceContainer, module), branch);

        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            AppSettings.CloseProcessDialog.Value = true;
            AppSettings.DontConfirmPushNewBranch.Value = true;
            AppSettings.DontConfirmAddTrackingRef.Value = true;
            form.Show();
            CheckBox createPullRequest = form.FindControl<CheckBox>("_createPullRequestCB")
                ?? throw new InvalidOperationException("The create-pull-request checkbox was not created.");

            createPullRequest.IsEnabled.Should().BeTrue();
            createPullRequest.IsChecked = true;
            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            recorder.Arguments.Should().ContainSingle();
            if (expectedUrl is null)
            {
                shell.DidNotReceive().TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>());
            }
            else
            {
                shell.Received(1).TryLaunch(expectedUrl, WinFormsShims.OsShellLaunchKind.OpenUri);
            }
        }
        finally
        {
            shellField.SetValue(null, previousShell);
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.DontConfirmPushNewBranch.Value = dontConfirmNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = dontConfirmTracking;
        }
    }

    [AvaloniaTest]
    public void FormPush_should_enable_and_route_the_repository_host_pull_request_continuation()
    {
        GitModule module = CreateRepositoryAndRemote();
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        bool dontConfirmNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool dontConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        IRepositoryHostPlugin host = Substitute.For<IRepositoryHostPlugin>();
        host.GitModuleIsRelevantToMe().Returns(true);
        PluginRegistry.GitHosters.Add(host);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(Arg.Any<Type>()).Returns(call => _serviceContainer.GetService(call.Arg<Type>()));
        using FormPush form = new(commands);

        try
        {
            AppSettings.CloseProcessDialog.Value = true;
            AppSettings.DontConfirmPushNewBranch.Value = true;
            AppSettings.DontConfirmAddTrackingRef.Value = true;
            form.Show();
            CheckBox createPullRequest = form.FindControl<CheckBox>("_createPullRequestCB")
                ?? throw new InvalidOperationException("The create-pull-request checkbox was not created.");

            createPullRequest.IsEnabled.Should().BeTrue();
            createPullRequest.IsChecked = true;
            Button push = form.FindControl<Button>("Push")!;
            Point point = push.TranslatePoint(new Rect(push.Bounds.Size).Center, form)!.Value;
            form.MouseDown(point, MouseButton.Left);
            form.MouseUp(point, MouseButton.Left);

            GitModule remote = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _bareRemoteDirectory);
            remote.RevParse($"refs/heads/{module.GetSelectedBranch()}").Should().Be(module.GetCurrentCheckout());
            commands.Received(1).StartCreatePullRequest(form);
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.DontConfirmPushNewBranch.Value = dontConfirmNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = dontConfirmTracking;
            PluginRegistry.GitHosters.Remove(host);
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void StartPushDialog_should_push_the_current_branch_to_a_local_bare_remote()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        bool dontConfirmNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool dontConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        try
        {
            GitModule module = CreateRepositoryAndRemote();
            ObjectId localCommit = module.GetCurrentCheckout();
            string branch = module.GetSelectedBranch();
            GitUICommands commands = new(_serviceContainer, module);
            FormPush owner = new(commands);
            owner.Show();

            bool result;
            bool pushCompleted;
            try
            {
                result = commands.StartPushDialog(owner, pushOnShow: true, forceWithLease: false, out pushCompleted);
            }
            finally
            {
                owner.Close();
            }

            GitModule remoteModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _bareRemoteDirectory);
            result.Should().BeTrue();
            pushCompleted.Should().BeTrue();
            remoteModule.RevParse($"refs/heads/{branch}").Should().Be(localCommit);
            module.GetSetting($"branch.{branch}.remote").Should().Be("origin");
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.DontConfirmPushNewBranch.Value = dontConfirmNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = dontConfirmTracking;
        }
    }

    [AvaloniaTest]
    public void FormPush_should_push_only_to_the_selected_case_distinct_remote([Values] bool selectExplicitly)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        GitModule module = CreateRepositoryAndRemote();
        string destination = Path.Combine(_workingDirectory, ".git", "upper-remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", destination.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "Origin", destination.Quote() }).Should().BeTrue();
        string branch = module.GetSelectedBranch();
        module.SetSetting($"branch.{branch}.remote", selectExplicitly ? "origin" : "Origin");
        module.SetSetting($"branch.{branch}.merge", selectExplicitly ? "refs/heads/original-target" : $"refs/heads/{branch}");

        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
        if (selectExplicitly)
        {
            remotes.SelectedItem = remotes.Items.Cast<string>().Single(remote => remote == "Origin");
            Dispatcher.UIThread.RunJobs();
        }

        string? selected = remotes.SelectedItem as string;
        string? displayedDestination = form.FindControl<ComboBox>("PushDestination")!.Text;
        form.FindControl<Button>("Push")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        IGitExecutorProvider executorProvider = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
        GitModule selectedRemote = new(executorProvider, destination);
        GitModule otherRemote = new(executorProvider, _bareRemoteDirectory);
        selectedRemote.RevParse($"refs/heads/{branch}").Should().Be(module.GetCurrentCheckout());
        otherRemote.RevParse($"refs/heads/{branch}").IsZero.Should().BeTrue();
        selected.Should().Be("Origin");
        displayedDestination.Should().Be(destination);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormPush_should_keep_the_reviewed_remote_after_a_script_modal(bool closeBeforeGit)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        GitModule module = CreateRepositoryAndRemote();
        string alternate = Path.Combine(_workingDirectory, ".git", "alternate.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", alternate.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "other", alternate.Quote() }).Should().BeTrue();
        string branch = module.GetSelectedBranch();
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        _serviceContainer.RemoveService(typeof(IScriptsRunner));
        _serviceContainer.AddService(typeof(IScriptsRunner), scripts);
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        List<ScriptEvent> events = [];
        ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
        Button push = form.FindControl<Button>("Push")!;
        using TranslationTestScope translation = new("");
        using UpstreamTaskDialogObserver modal = new(dialog =>
        {
            form.ClickControl(remotes);
            form.ClickControl(push);
            remotes.SelectedItem.Should().Be("origin");
            UpstreamTaskDialogObserver.Click(dialog, "OK");
        });
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), form).Returns(call =>
        {
            events.Add(call.Arg<ScriptEvent>());
            if (events.Count == 1)
            {
                if (closeBeforeGit)
                {
                    form.Close();
                }
                else
                {
                    GitUI.Compat.TaskDialogPage confirmation = new() { Caption = "Before push script" };
                    confirmation.Buttons.Add(GitUI.Compat.TaskDialogButton.OK);
                    GitUI.Compat.TaskDialog.ShowDialog(form, confirmation);
                }
            }

            return true;
        });

        form.Show();
        try
        {
            remotes.SelectedItem.Should().Be("origin");
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(push);

            modal.Failure.Should().BeNull();
            modal.Count.Should().Be(closeBeforeGit ? 0 : 1);
            IGitExecutorProvider executors = _serviceContainer.GetRequiredService<IGitExecutorProvider>();
            GitModule origin = new(executors, _bareRemoteDirectory);
            GitModule other = new(executors, alternate);
            string reference = $"refs/heads/{branch}";
            other.RevParse(reference).IsZero.Should().BeTrue();
            if (closeBeforeGit)
            {
                origin.RevParse(reference).IsZero.Should().BeTrue();
                events.Should().Equal(ScriptEvent.BeforePush);
            }
            else
            {
                origin.RevParse(reference).Should().Be(module.GetCurrentCheckout());
                events.Should().Equal(ScriptEvent.BeforePush, ScriptEvent.AfterPush);
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_keep_the_approved_branch_when_force_confirmation_reenters()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        GitModule module = CreateRepositoryAndRemote();
        TestConsoleCommandRecorder recorder = TestConsoleCommandRecorder.Install(_serviceContainer);
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        ComboBox remoteBranch = form.FindControl<ComboBox>("RemoteBranch")!;
        ComboBox recursiveSubmodules = form.FindControl<ComboBox>("RecursiveSubmodules")!;
        int confirmations = 0;
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(Substitute.For<IClassicDesktopStyleApplicationLifetime>());
        using IDisposable modal = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            confirmations++;
            form.ClickControl(remoteBranch);
            form.ClickControl(form.FindControl<Button>("Push")!);
            dialog.AnswerMessageBox(accept: true);
        });
        form.Show();
        try
        {
            remoteBranch.Text = "approved";
            recursiveSubmodules.SelectedIndex = 2;
            form.FindControl<CheckBox>("ForcePushBranches")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(form.FindControl<Button>("Push")!);

            confirmations.Should().Be(1);
            string arguments = recorder.Arguments.Should().ContainSingle().Which;
            arguments.Should().Contain("--force-with-lease").And.Contain("--recurse-submodules=on-demand");
            arguments.Should().Contain("refs/heads/approved").And.NotContain("unapproved");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_push_to_a_portable_local_path_without_a_configured_remote()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "remove", "origin" });
        string branch = module.GetSelectedBranch();
        ObjectId localCommit = module.GetCurrentCheckout();
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            form.FindControl<RadioButton>("PushToUrl")!.IsChecked = true;
            form.FindControl<ComboBox>("PushDestination")!.Text = _bareRemoteDirectory;
            Button push = form.FindControl<Button>("Push")!;
            push.IsEnabled.Should().BeTrue("an absolute local destination is valid on every desktop platform");
            push.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            GitModule remoteModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _bareRemoteDirectory);
            remoteModule.RevParse($"refs/heads/{branch}").Should().Be(localCommit);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforePush, ScriptEvent.AfterPush);
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void FormPush_should_push_a_selected_tag_to_the_remote()
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { "v1.0" });
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            form.FindControl<TabControl>("TabControlTagBranch")!.SelectedItem = form.FindControl<TabItem>("TagTab")!;
            form.FindControl<ComboBox>("TagComboBox")!.Text = "v1.0";
            Button push = form.FindControl<Button>("Push")!;
            push.IsEnabled.Should().BeTrue();
            push.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            GitModule remoteModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _bareRemoteDirectory);
            remoteModule.RevParse("refs/tags/v1.0").Should().Be(module.RevParse("refs/tags/v1.0"));
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void StartPushDialog_should_pull_merge_and_retry_a_rejected_push(bool changeRemoteWhilePending)
    {
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        GitPullAction? autoPull = AppSettings.AutoPullOnPushRejectedAction;
        GitPullAction defaultPull = AppSettings.DefaultPullAction;
        bool dontConfirmNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool dontConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        string updaterDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.PushUpdater-{Guid.NewGuid():N}");
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.AutoPullOnPushRejectedAction.Value = GitPullAction.Merge;
        AppSettings.DefaultPullAction.Value = GitPullAction.Merge;
        AppSettings.DontConfirmPushNewBranch.Value = true;
        AppSettings.DontConfirmAddTrackingRef.Value = true;
        try
        {
            GitModule module = CreateRepositoryAndRemote();

            // Complete the fixture's merge without opening the user's Git editor.
            module.SetSetting("core.editor", ":");
            string branch = module.GetSelectedBranch();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "-u", "origin", $"{branch}:{branch}" });

            module.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", _bareRemoteDirectory, updaterDirectory });
            GitModule updater = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), updaterDirectory);
            updater.SetSetting("user.name", "Remote Test");
            updater.SetSetting("user.email", "remote@example.com");
            File.WriteAllText(Path.Combine(updaterDirectory, "remote.txt"), "remote change\n");
            updater.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "remote.txt" });
            updater.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "remote change".Quote() });
            updater.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "--quiet", "origin", branch });

            File.WriteAllText(Path.Combine(_workingDirectory, "local.txt"), "local change\n");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "local.txt" });
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "local change".Quote() });

            string alternate = Path.Combine(_workingDirectory, ".git", "alternate.git");
            if (changeRemoteWhilePending)
            {
                module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", alternate.Quote() }).Should().BeTrue();
                module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "other", alternate.Quote() }).Should().BeTrue();
            }

            GitUICommands commands = new(_serviceContainer, module);
            FormPush owner = new(commands);
            if (changeRemoteWhilePending)
            {
                IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
                _serviceContainer.RemoveService(typeof(IScriptsRunner));
                _serviceContainer.AddService(typeof(IScriptsRunner), scripts);
                scripts.RunEventScripts(Arg.Any<ScriptEvent>(), Arg.Any<FormPull>()).Returns(true);
                scripts.RunEventScripts(Arg.Any<ScriptEvent>(), owner).Returns(call =>
                {
                    if (call.Arg<ScriptEvent>() == ScriptEvent.BeforePush)
                    {
                        owner.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!.SelectedItem = "other";
                        owner.FindControl<RadioButton>("PushToUrl")!.IsChecked = true;
                    }

                    return true;
                });
            }

            owner.Show();
            bool result;
            bool pushCompleted;
            try
            {
                if (changeRemoteWhilePending)
                {
                    owner.FindControl<Button>("Push")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    result = pushCompleted = owner.DialogResult == WinFormsShims.DialogResult.OK;
                }
                else
                {
                    result = commands.StartPushDialog(owner, pushOnShow: true, forceWithLease: false, out pushCompleted);
                }
            }
            finally
            {
                owner.Close();
            }

            GitModule remoteModule = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _bareRemoteDirectory);
            result.Should().BeTrue();
            pushCompleted.Should().BeTrue();
            remoteModule.RevParse($"refs/heads/{branch}").Should().Be(module.GetCurrentCheckout());
            module.GetRevision(module.GetCurrentCheckout(), shortFormat: false, loadRefs: false).ParentIds
                .Should().HaveCount(2, "the rejected push should pull with merge before retrying");
            if (changeRemoteWhilePending)
            {
                GitModule alternateRemote = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), alternate);
                alternateRemote.RevParse($"refs/heads/{branch}").IsZero.Should().BeTrue();
            }
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = closeProcessDialog;
            AppSettings.AutoPullOnPushRejectedAction.Value = autoPull;
            AppSettings.DefaultPullAction.Value = defaultPull;
            AppSettings.DontConfirmPushNewBranch.Value = dontConfirmNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = dontConfirmTracking;
            if (Directory.Exists(updaterDirectory))
            {
                TestDirectory.Delete(updaterDirectory);
            }
        }
    }

    [AvaloniaTest]
    public void Changing_remote_should_restore_an_empty_local_branch_from_the_real_repository([Values] bool empty)
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "second", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        string currentBranch = module.GetSelectedBranch();
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            form.Show();
            ComboBox branches = form.FindControl<ComboBox>("_NO_TRANSLATE_Branch")!;
            ComboBox remotes = form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!;
            branches.SelectedIndex = -1;
            branches.Text = empty ? string.Empty : "feature";
            remotes.SelectedItem = remotes.Items.Cast<string>().Single(remote => remote == "second");
            Dispatcher.UIThread.RunJobs();

            branches.Text.Should().Be(empty ? currentBranch : "feature");
            if (empty)
            {
                GitRef fallback = branches.Items.OfType<GitRef>().Should().ContainSingle().Subject;
                branches.SelectedItem.Should().Be(currentBranch);
                fallback.Module.Should().BeSameAs(module);
                fallback.Name.Should().Be(currentBranch);
                fallback.Remote.Should().Be("second");
            }

            form.FindControl<ComboBox>("RemoteBranch")!.Text.Should().Be(empty ? currentBranch : "feature");
            form.FindControl<ComboBox>("PushDestination")!.Text.Should().Be(_bareRemoteDirectory);
            form.FindControl<Button>("Push")!.IsEnabled.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    private GitModule CreateRepositoryAndRemote()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "tracked.txt"), "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", _bareRemoteDirectory });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", _bareRemoteDirectory });
        return module;
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Result { get; set; }
        public Action? DuringShow { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            DuringShow?.Invoke();
            return buttons is WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel
                ? Result
                : WinFormsShims.DialogResult.OK;
        }
    }

    [AvaloniaTest]
    public void FormPush_should_build_branch_all_and_tag_push_arguments()
    {
        GitModule module = CreateRepositoryAndRemote();
        TestConsoleCommandRecorder recorder = TestConsoleCommandRecorder.Install(_serviceContainer);
        bool previousCloseProcessDialog = AppSettings.CloseProcessDialog;
        bool previousConfirmNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool previousConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        int previousRecursiveSubmodules = AppSettings.RecursiveSubmodules;
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            AppSettings.CloseProcessDialog.Value = true;
            AppSettings.DontConfirmPushNewBranch.Value = true;
            AppSettings.DontConfirmAddTrackingRef.Value = true;
            ComboBox branches = form.FindControl<ComboBox>("_NO_TRANSLATE_Branch")!;
            ComboBox remoteBranch = form.FindControl<ComboBox>("RemoteBranch")!;
            ComboBox recursiveSubmodules = form.FindControl<ComboBox>("RecursiveSubmodules")!;
            CheckBox forceWithLease = form.FindControl<CheckBox>("ckForceWithLease")!;
            TabControl tabs = form.FindControl<TabControl>("TabControlTagBranch")!;
            TabItem branchTab = form.FindControl<TabItem>("BranchTab")!;
            TabItem tagTab = form.FindControl<TabItem>("TagTab")!;
            ComboBox tags = form.FindControl<ComboBox>("TagComboBox")!;
            CheckBox forceTags = form.FindControl<CheckBox>("ForcePushTags")!;

            tabs.SelectedItem = branchTab;
            branches.SelectedItem = module.GetSelectedBranch();
            branches.Text = module.GetSelectedBranch();
            remoteBranch.Text = "published-main";
            recursiveSubmodules.SelectedIndex = 2;
            forceWithLease.IsChecked = true;
            form.FindControl<CheckBox>("ReplaceTrackingReference")!.IsChecked = true;
            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            string branchArguments = recorder.Arguments.Should().ContainSingle().Which;
            branchArguments.Should().Contain("--force-with-lease");
            branchArguments.Should().Contain("--recurse-submodules=on-demand");
            branchArguments.Should().Contain("-u");
            branchArguments.Should().Contain("refs/heads/published-main");

            branches.SelectedItem = "[ All ]";
            branches.Text = "[ All ]";
            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            recorder.Arguments.Should().HaveCount(2);
            recorder.Arguments[1].Should().Contain("--all");

            tabs.SelectedItem = tagTab;
            tags.Text = "v1.0";
            forceTags.IsChecked = true;
            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            recorder.Arguments.Should().HaveCount(3);
            string tagArguments = recorder.Arguments[2];
            tagArguments.Should().Contain("push -f --progress");
            tagArguments.Should().Contain("tag v1.0");

            tags.Text = "[ All ]";
            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            recorder.Arguments.Should().HaveCount(4);
            recorder.Arguments[3].Should().Contain("--tags");
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = previousCloseProcessDialog;
            AppSettings.DontConfirmPushNewBranch.Value = previousConfirmNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = previousConfirmTracking;
            AppSettings.RecursiveSubmodules.Value = previousRecursiveSubmodules;
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_activate_the_force_binding_when_the_tag_page_is_selected()
    {
        GitModule module = CreateRepositoryAndRemote();
        FormPush form = new(new GitUICommands(_serviceContainer, module));
        try
        {
            TabControl tabs = form.FindControl<TabControl>("TabControlTagBranch")!;
            CheckBox forceWithLease = form.FindControl<CheckBox>("ckForceWithLease")!;
            CheckBox forceTags = form.FindControl<CheckBox>("ForcePushTags")!;

            forceWithLease.IsChecked = true;

            forceTags.IsChecked.Should().BeFalse("the WinForms binding on the hidden tag page is not active yet");

            tabs.SelectedItem = form.FindControl<TabItem>("TagTab")!;

            forceTags.IsChecked.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_open_bulk_selection_from_either_mouse_button_and_dispatch_actions()
    {
        GitModule module = CreateRepositoryAndRemote();
        string currentBranch = module.GetSelectedBranch();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "-u", "origin", currentBranch });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "local-only" });
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            form.FindControl<TabControl>("TabControlTagBranch")!.SelectedItem = form.FindControl<TabItem>("MultipleBranchTab");
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            SourceDataGridView grid = form.FindControl<SourceDataGridView>("BranchGrid")!;
            Control pushHeader = grid.Columns.Single(column => column.Name == "PushColumn");
            Control forceHeader = grid.Columns.Single(column => column.Name == "ForceColumn");
            ContextMenu menu = pushHeader.ContextMenu!;

            ClickHeader(forceHeader, MouseButton.Left);
            menu.IsOpen.Should().BeFalse();

            ClickHeader(pushHeader, MouseButton.Left);
            menu.IsOpen.Should().BeTrue();
            Choose("selectTrackedToolStripMenuItem");
            PushCheckBoxes().Count(checkBox => checkBox.IsChecked == true).Should().Be(1);

            ClickHeader(pushHeader, MouseButton.Right);
            menu.IsOpen.Should().BeTrue();
            Choose("selectAllToolStripMenuItem");
            PushCheckBoxes().Count(checkBox => checkBox.IsChecked == true).Should().Be(2);

            ClickHeader(pushHeader, MouseButton.Left);
            Choose("unselectAllToolStripMenuItem");
            PushCheckBoxes().Should().OnlyContain(checkBox => checkBox.IsChecked == false);

            CheckBox[] PushCheckBoxes() => [.. grid.GetVisualDescendants().OfType<CheckBox>()
                .Where(checkBox => Grid.GetColumn(checkBox) == 3)];

            void Choose(string name)
            {
                menu.Items.OfType<MenuItem>().Single(item => item.Name == name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Dispatcher.UIThread.RunJobs();
            }

            void ClickHeader(Control header, MouseButton button)
            {
                Avalonia.Point point = header.TranslatePoint(new Avalonia.Rect(header.Bounds.Size).Center, form)!.Value;
                Visual hit = form.InputHitTest(point).Should().BeAssignableTo<Visual>().Subject;
                hit.GetSelfAndVisualAncestors().Should().Contain(header);
                form.MouseMove(point);
                form.MouseDown(point, button);
                form.MouseUp(point, button);
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(0)]
    [TestCase(12)]
    public void FormPush_should_align_branch_headers_and_rows(int extraBranches)
    {
        GitModule module = CreateRepositoryAndRemote();
        for (int index = 0; index < extraBranches; index++)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { $"extra-{index}" });
        }

        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            form.FindControl<TabControl>("TabControlTagBranch")!.SelectedItem = form.FindControl<TabItem>("MultipleBranchTab");
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            SourceDataGridView grid = form.FindControl<SourceDataGridView>("BranchGrid")!;
            Grid row = grid.GetVisualDescendants().OfType<TextBox>()
                .First(textBox => Grid.GetColumn(textBox) == 0).GetVisualParent<Grid>()!;

            foreach (Control cell in row.Children)
            {
                int column = Grid.GetColumn(cell);
                Control header = grid.Columns[column];
                double headerStart = header.TranslatePoint(default, form)!.Value.X;
                double rowStart = row.TranslatePoint(default, form)!.Value.X
                    + row.ColumnDefinitions.Take(column).Sum(definition => definition.ActualWidth);
                rowStart.Should().BeApproximately(headerStart, 1, $"column {header.Name} should start at the same position in the header and row");
                row.ColumnDefinitions[column].ActualWidth.Should().BeApproximately(header.Bounds.Width, 1,
                    $"column {header.Name} should have the same width in the header and row");
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_use_the_full_configured_remote_prefix_for_cached_branches([Values] bool multipleBranches)
    {
        using AppSettingsTestScope settings = new();
        GitModule module = CreateRepositoryAndRemote();
        string localBranch = module.GetSelectedBranch();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "team/review", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "team/reviewer", _bareRemoteDirectory.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/team/review/topic/first", "HEAD" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { "refs/remotes/team/reviewer/other", "HEAD" }).Should().BeTrue();
        module.SetSetting($"branch.{localBranch}.remote", "team/review");
        module.SetSetting($"branch.{localBranch}.merge", $"refs/heads/{localBranch}");

        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        form.FindControl<ComboBox>("_NO_TRANSLATE_Remotes")!.SelectedItem.Should().Be("team/review");
        if (multipleBranches)
        {
            form.FindControl<TabControl>("TabControlTagBranch")!.SelectedItem = form.FindControl<TabItem>("MultipleBranchTab");
            form.UpdateLayout();
            SourceDataGridView grid = form.FindControl<SourceDataGridView>("BranchGrid")!;
            grid.GetVisualDescendants().OfType<TextBox>()
                .Where(textBox => Grid.GetColumn(textBox) == 1 && !string.IsNullOrEmpty(textBox.Text))
                .Select(textBox => textBox.Text).Should().ContainSingle().Which.Should().Be("topic/first");
        }
        else
        {
            form.FindControl<ComboBox>("RemoteBranch")!.Items.Cast<string>().Should().Equal(localBranch, "topic/first");
        }
    }

    [AvaloniaTest]
    public void FormPush_should_hide_the_push_and_force_glyphs_for_a_remote_only_branch()
    {
        GitModule module = CreateRepositoryAndRemote();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "origin", "remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "-D", "remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("fetch") { "origin" });
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            form.FindControl<TabControl>("TabControlTagBranch")!.SelectedItem = form.FindControl<TabItem>("MultipleBranchTab");
            form.UpdateLayout();
            SourceDataGridView grid = form.FindControl<SourceDataGridView>("BranchGrid")!;
            TextBox remote = grid.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => Grid.GetColumn(textBox) == 1 && textBox.Text == "remote-only");
            Grid row = remote.GetVisualParent<Grid>()!;
            CheckBox[] actions = [.. row.Children.OfType<CheckBox>().Where(checkBox => checkBox.IsEffectivelyVisible)];
            actions.Select(Grid.GetColumn).Should().Equal(5);
            actions.Single().IsEnabled.Should().BeTrue();
            CheckBox[] lockedActions = [.. row.Children.OfType<CheckBox>().Where(checkBox => Grid.GetColumn(checkBox) is 3 or 4)];
            lockedActions.Should().HaveCount(2).And.OnlyContain(checkBox => !checkBox.IsEnabled);

            ContextMenu menu = grid.Columns.Single(column => column.Name == "PushColumn").ContextMenu!;
            menu.Items.OfType<MenuItem>().Single(item => item.Name == "selectAllToolStripMenuItem")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            row.Children.OfType<CheckBox>().Should().OnlyContain(checkBox => checkBox.IsChecked == false);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormPush_should_build_mutually_exclusive_multiple_branch_actions()
    {
        GitModule module = CreateRepositoryAndRemote();
        string currentBranch = module.GetSelectedBranch();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("push") { "origin", $"{currentBranch}:{currentBranch}", "feature:feature", "remote-only:remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "-D", "remote-only" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("fetch") { "origin" });

        TestConsoleCommandRecorder recorder = TestConsoleCommandRecorder.Install(_serviceContainer);
        bool previousCloseProcessDialog = AppSettings.CloseProcessDialog;
        bool previousConfirmTracking = AppSettings.DontConfirmAddTrackingRef.Value;
        int previousRecursiveSubmodules = AppSettings.RecursiveSubmodules;
        using FormPush form = new(new GitUICommands(_serviceContainer, module));
        form.Show();
        try
        {
            AppSettings.CloseProcessDialog.Value = true;
            AppSettings.DontConfirmAddTrackingRef.Value = true;
            TabControl tabs = form.FindControl<TabControl>("TabControlTagBranch")!;
            tabs.SelectedItem = form.FindControl<TabItem>("MultipleBranchTab")!;
            form.UpdateLayout();
            SourceDataGridView grid = form.FindControl<SourceDataGridView>("BranchGrid")!;
            Grid current = FindRow(currentBranch);
            Grid feature = FindRow("feature");
            Grid remoteOnly = FindRow("remote-only", column: 1);

            ActionCell(current, 3).IsChecked = true;
            ActionCell(feature, 4).IsChecked = true;
            ActionCell(remoteOnly, 5).IsChecked = true;

            form.PushAndShowDialogWhenFailed(form).Should().Be(WinFormsShims.DialogResult.OK);
            string arguments = recorder.Arguments.Should().ContainSingle().Which;
            arguments.Should().Contain($"refs/heads/{currentBranch}:refs/heads/{currentBranch}");
            arguments.Should().Contain("+refs/heads/feature:refs/heads/feature");
            arguments.Should().Contain(":refs/heads/remote-only");

            ActionCell(feature, 5).IsChecked = true;
            ActionCell(feature, 3).IsChecked.Should().BeFalse();
            ActionCell(feature, 4).IsChecked.Should().BeFalse();
            ActionCell(feature, 5).IsChecked.Should().BeTrue();

            Grid FindRow(string text, int column = 0)
                => grid.GetVisualDescendants().OfType<TextBox>()
                    .Single(textBox => Grid.GetColumn(textBox) == column && textBox.Text == text)
                    .GetVisualParent<Grid>()!;

            static CheckBox ActionCell(Grid row, int column)
                => row.Children.OfType<CheckBox>().Single(checkBox => Grid.GetColumn(checkBox) == column);
        }
        finally
        {
            AppSettings.CloseProcessDialog.Value = previousCloseProcessDialog;
            AppSettings.DontConfirmAddTrackingRef.Value = previousConfirmTracking;
            AppSettings.RecursiveSubmodules.Value = previousRecursiveSubmodules;
            form.Close();
        }
    }
}
