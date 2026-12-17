using System.ComponentModel.Design;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
using GitExtensions.Plugins.DeleteUnusedBranches;
using GitExtUtils;
using GitUI;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class DeleteUnusedBranchesPluginTests
{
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

        _workingDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.Avalonia.DeleteUnusedBranchesTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void Delete_unused_branches_form_should_construct_with_original_layout_and_translation_keys()
    {
        using DeleteUnusedBranchesForm form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        form.Width.Should().Be(760);
        form.Height.Should().Be(500);
        form.MinWidth.Should().Be(600);
        form.MinHeight.Should().Be(400);
        form.FindControl<ListBox>("BranchesGrid").Should().NotBeNull();
        Border deleteColumn = form.FindControl<Border>("_NO_TRANSLATE_deleteDataGridViewCheckBoxColumn")!;
        deleteColumn.Child.Should().BeSameAs(form.FindControl<CheckBox>("checkBoxHeaderCell"));
        form.FindControl<Grid>("tableLayoutPanel1").Should().NotBeNull();
        form.FindControl<Button>("RefreshBtn")!.Height.Should().Be(25);
        form.FindControl<Button>("Delete")!.Width.Should().Be(75);
        form.FindControl<Button>("Cancel")!.Width.Should().Be(75);

        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "includeSessionRefs", "Text", "Include agentic session refs");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "nameDataGridViewTextBoxColumn", "HeaderText", "Name");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "dateDataGridViewTextBoxColumn", "HeaderText", "Last activity");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "Author", "HeaderText", "Last author");
        translation.Received(1).AddTranslationItem(
            nameof(DeleteUnusedBranchesForm), "Message", "HeaderText", "Last message");
        translation.DidNotReceive().AddTranslationItem(
            nameof(DeleteUnusedBranchesForm),
            "_NO_TRANSLATE_deleteDataGridViewCheckBoxColumn",
            Arg.Any<string>(),
            Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(DeleteUnusedBranchesForm),
            "_NO_TRANSLATE_Remote",
            Arg.Any<string>(),
            Arg.Any<string>());
    }

    [AvaloniaTest]
    public void Delete_unused_branches_plugin_should_expose_its_embedded_icon()
    {
        DeleteUnusedBranchesPlugin plugin = new();

        plugin.Id.Should().Be(new Guid("DC3CA904-B9A5-4FE8-BF63-5B8EE9C2DDAC"));
        PluginIconProvider.GetIcon(plugin).Should().NotBeNull();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Delete_unused_branches_form_should_find_and_sort_local_branches_and_honor_the_confirmation_owner(bool close)
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(zeta|alpha)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        Button? delete = null;
        DeleteUnusedBranchesForm? owningForm = null;
        bool confirmedOnUiThread = false;
        StubMessageBoxHost messageBoxHost = new()
        {
            OnConfirmation = _ =>
            {
                confirmedOnUiThread = Dispatcher.UIThread.CheckAccess();
                if (close)
                {
                    owningForm!.Close();
                }
                else if (confirmedOnUiThread)
                {
                    delete!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, delete));
                }
            },
        };
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;

        try
        {
            using DeleteUnusedBranchesForm form = new(settings, module, commands, plugin);
            owningForm = form;
            ListBox branchesGrid = form.FindControl<ListBox>("BranchesGrid")!;
            TextBlock status = form.FindControl<TextBlock>("lblStatus")!;
            LoadSettings(form);

            await RefreshObsoleteBranchesAsync(form);

            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name).Should().BeEquivalentTo("alpha", "zeta");
            branchesGrid.Items.Cast<Branch>().Should().OnlyContain(branch => branch.Delete);
            status.Text.Should().Be("2/2 branches selected.");

            SortBy(form, nameof(Branch.Name));
            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name)
                .Should().ContainInOrder("alpha", "zeta");
            SortBy(form, nameof(Branch.Name));
            branchesGrid.Items.Cast<Branch>().Select(branch => branch.Name)
                .Should().ContainInOrder("zeta", "alpha");

            delete = form.FindControl<Button>("Delete")!;
            delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, delete));
            await DeleteOperations(form).JoinPendingOperationsAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

            confirmedOnUiThread.Should().BeTrue();
            string remaining = module.GitExecutable.GetOutput(new GitArgumentBuilder("branch") { "--list", "alpha", "zeta" });
            if (close)
            {
                remaining.Should().Contain("alpha").And.Contain("zeta");
            }
            else
            {
                remaining.Should().BeNullOrWhiteSpace();
            }

            form.HasDeletedBranch.Should().Be(!close);
            commands.RepoChangedNotifier.Received(close ? 0 : 1).Notify();
            messageBoxHost.Messages.Should().ContainSingle(message => message.Contains("2 selected branches"));
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    public async Task Delete_unused_branches_input_should_invalidate_filters_and_remove_only_the_approved_local_ref()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        DeleteUnusedBranchesFormSettings defaults = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(zeta|alpha)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);

        using InitializedTestForm owner = new();
        using IDisposable messageBoxes = DialogTestSupport.UseNativeMessageBoxes();
        owner.Show();
        ObjectId checkout = module.GetCurrentCheckout();
        List<bool> decisions = [false, true];
        List<WindowBase?> parents = [];
        using IDisposable confirmations = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            if (dialog.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => Equals(button.Content, "OK")) is { } warning)
            {
                dialog.ClickControl(warning);
                return;
            }

            parents.Add(dialog.Owner);
            dialog.AnswerMessageBox(decisions[parents.Count - 1]);
        });
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(20));
        using DeleteUnusedBranchesForm form = new(defaults, module, commands, plugin);
        form.Show(owner);
        try
        {
            ListBox list = form.FindControl<ListBox>("BranchesGrid")!;
            TextBox regex = form.FindControl<TextBox>("regexFilter")!;
            Button refresh = form.FindControl<Button>("RefreshBtn")!;
            Button delete = form.FindControl<Button>("Delete")!;
            Button cancel = form.FindControl<Button>("Cancel")!;
            await WaitForRowsAsync(list, 2);
            NumericUpDown age = form.FindControl<NumericUpDown>("olderThanDays")!;
            age.IsKeyboardFocusWithin.Should().BeFalse();
            age.GetVisualDescendants().OfType<TextBox>().Single().SelectedText.Should().BeNullOrEmpty();
            foreach (string name in new[]
            {
                "useRegexFilter", "useRegexCaseInsensitive", "regexDoesNotMatch",
                "includeUnmergedBranches", "includeSessionRefs",
            })
            {
                CheckBox option = form.FindControl<CheckBox>(name)!;
                bool? initial = option.IsChecked;
                form.ClickControl(option);
                option.IsChecked.Should().NotBe(initial, name);
                list.ItemCount.Should().Be(0, name);
                form.ClickControl(option);
                await RefreshAsync();
            }

            TextBox mergedInto = form.FindControl<TextBox>("mergedIntoBranch")!;
            ReplaceText(mergedInto, "zeta");
            list.ItemCount.Should().Be(0);
            ReplaceText(mergedInto, "HEAD");
            await RefreshAsync();

            CheckBox includeRemote = form.FindControl<CheckBox>("IncludeRemoteBranches")!;
            form.ClickControl(includeRemote);
            includeRemote.IsChecked.Should().BeTrue();
            list.ItemCount.Should().Be(0);
            TextBox remote = form.FindControl<TextBox>("_NO_TRANSLATE_Remote")!;
            remote.IsEffectivelyEnabled.Should().BeTrue();
            ReplaceText(remote, "fixture-remote");
            remote.Text.Should().Be("fixture-remote");
            ReplaceText(remote, "origin");
            form.ClickControl(includeRemote);
            await RefreshAsync();

            NumericUpDown days = form.FindControl<NumericUpDown>("olderThanDays")!;
            TextBox daysInput = days.GetVisualDescendants().OfType<TextBox>().Single();
            form.ClickControl(daysInput);
            form.PressKey(Key.Up, PhysicalKey.ArrowUp);
            days.Value.Should().Be(1);
            list.ItemCount.Should().Be(0);
            form.PressKey(Key.Down, PhysicalKey.ArrowDown);
            days.Value.Should().Be(0);
            await RefreshAsync();
            form.ClickControl(regex);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput("^alpha$");
            list.ItemCount.Should().Be(0);
            form.ClickControl(refresh);
            await WaitForRowsAsync(list, 1);
            Branch target = list.Items.OfType<Branch>().Single();
            target.Name.Should().Be("alpha");
            using IDisposable? frame = form.CaptureRenderedFrame();
            CheckBox check = list.ContainerFromItem(target)!.GetVisualDescendants().OfType<CheckBox>().Single();
            form.ClickControl(check);
            target.Delete.Should().BeFalse();
            form.PressKey(Key.Space, PhysicalKey.Space);
            target.Delete.Should().BeTrue();
            form.ClickControl(delete);
            await DeleteOperations(form).JoinPendingOperationsAsync(timeout.Token);
            LocalBranches().Should().Contain("alpha").And.Contain("zeta");
            form.IsVisible.Should().BeTrue();
            form.ClickControl(delete);
            await DeleteOperations(form).JoinPendingOperationsAsync(timeout.Token);
            LocalBranches().Should().NotContain("alpha").And.Contain("zeta");
            parents.Should().Equal(form, form);
            form.HasDeletedBranch.Should().BeTrue();
            form.CancelButton.Should().BeSameAs(cancel);
            form.PressKey(Key.Escape, PhysicalKey.Escape);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.Cancel);
            form.Close();

            using DeleteUnusedBranchesForm reopened = new(defaults, module, commands, plugin);
            ListBox restored = reopened.FindControl<ListBox>("BranchesGrid")!;
            using IDisposable dismiss = DispatcherTimer.Run(() =>
            {
                if (timeout.IsCancellationRequested)
                {
                    reopened.Close();
                    return false;
                }

                if (!reopened.IsVisible || restored.ItemCount != 1)
                {
                    return true;
                }

                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                return reopened.IsVisible;
            }, TimeSpan.FromMilliseconds(20));
            reopened.ShowDialog(owner).Should().Be(WinFormsShims.DialogResult.Cancel);
            restored.Items.OfType<Branch>().Select(branch => branch.Name).Should().Equal("zeta");
            reopened.FindControl<TextBox>("regexFilter")!.Text.Should().Be(defaults.RegexFilter);
            module.GetCurrentCheckout().Should().Be(checkout);
        }
        finally
        {
            form.Close();
            owner.Close();
        }

        void ReplaceText(TextBox box, string text)
        {
            form.ClickControl(box);
            form.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            form.KeyTextInput(text);
        }

        async Task RefreshAsync()
        {
            form.ClickControl(form.FindControl<Button>("RefreshBtn")!);
            await WaitForRowsAsync(form.FindControl<ListBox>("BranchesGrid")!, 2);
        }

        string LocalBranches() => module.GitExecutable.GetOutput(new GitArgumentBuilder("branch") { "--list", "alpha", "zeta" });

        async Task WaitForRowsAsync(ListBox list, int count)
        {
            while (list.ItemCount != count)
            {
                await Task.Delay(20, timeout.Token);
            }
        }
    }

    [AvaloniaTest]
    public async Task Delete_unused_branches_should_sort_real_rows_from_each_source_header()
    {
        GitModule module = CreateRepository();
        string? originalCommitterDate = Environment.GetEnvironmentVariable("GIT_COMMITTER_DATE");
        try
        {
            AdvanceBranch("bravo", "Zulu Author", "2006-04-05T12:00:00+00:00");
            AdvanceBranch("zeta", "Alpha Author", "2007-04-05T12:00:00+00:00");
            AdvanceBranch("alpha", "Bravo Author", "2008-04-05T12:00:00+00:00");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", originalCommitterDate);
        }

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(alpha|bravo|zeta)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        try
        {
            form.Show();
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (grid.ItemCount != 3)
            {
                await Task.Delay(20, timeout.Token);
            }

            grid.Items.Cast<Branch>().Select(branch => branch.Date).Distinct().Should().HaveCount(3);
            AssertSort("nameDataGridViewTextBoxColumn", ["alpha", "bravo", "zeta"]);
            AssertSort("dateDataGridViewTextBoxColumn", ["bravo", "zeta", "alpha"]);
            AssertSort("Author", ["zeta", "alpha", "bravo"]);

            void AssertSort(string name, string[] ascending)
            {
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                Border header = form.FindControl<Border>(name)!;
                header.TryFindResource("GitExtensionsTransparentBrush", header.ActualThemeVariant, out object? transparent).Should().BeTrue();
                header.Background.Should().BeSameAs(transparent);
                Point target = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), form)!.Value;
                form.MouseDown(target, MouseButton.Left);
                form.MouseUp(target, MouseButton.Left);
                grid.Items.Cast<Branch>().Select(branch => branch.Name).Should().Equal(ascending);

                form.MouseDown(target, MouseButton.Right);
                form.MouseUp(target, MouseButton.Right);
                grid.Items.Cast<Branch>().Select(branch => branch.Name).Should().Equal(ascending);

                form.MouseDown(target, MouseButton.Left);
                form.MouseUp(target, MouseButton.Left);
                grid.Items.Cast<Branch>().Select(branch => branch.Name).Should().Equal(ascending.Reverse());
            }
        }
        finally
        {
            form.Close();
        }

        void AdvanceBranch(string branch, string author, string date)
        {
            Environment.SetEnvironmentVariable("GIT_COMMITTER_DATE", date);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--allow-empty", "--quiet", "--author", (author + " <author@example.test>").Quote(), "-m", branch })
                .Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "--force", branch, "HEAD" }).Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task SessionRefs_should_follow_the_checkbox_and_report_each_failed_deletion(bool includeByDefault)
    {
        using AppSettingsTestScope appSettings = new();
        AppSettings.SessionRefsFilters.Value = "--exclude=\"refs/agents/**\" --exclude=";
        GitModule module = CreateRepository();
        const string blockedRef = "refs/agents/a/blocked";
        const string removableRef = "refs/agents/b/removable";
        const string ignoredRef = "refs/keep/agents/c";
        foreach (string gitRef in new[] { blockedRef, removableRef, ignoredRef })
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { gitRef, "HEAD" }).Should().BeTrue();
        }

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitPlugin plugin = Substitute.For<IGitPlugin>();
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 365,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^no-matching-branch$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: includeByDefault);
        StubMessageBoxHost messageBoxHost = new();
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxHost;

        try
        {
            using DeleteUnusedBranchesForm form = new(settings, module, commands, plugin);
            LoadSettings(form);
            CheckBox? includeSessionRefs = form.FindControl<CheckBox>("includeSessionRefs");
            includeSessionRefs.Should().NotBeNull();
            includeSessionRefs!.IsChecked.Should().Be(includeByDefault);
            ListBox branchesGrid = form.FindControl<ListBox>("BranchesGrid")!;

            await RefreshObsoleteBranchesAsync(form);
            branchesGrid.Items.Should().HaveCount(includeByDefault ? 2 : 0);
            includeSessionRefs.IsChecked = true;
            await RefreshObsoleteBranchesAsync(form);
            Branch[] rows = branchesGrid.Items.Cast<Branch>().ToArray();
            rows.Select(row => row.Name).Should().BeEquivalentTo(blockedRef, removableRef);
            rows.Should().OnlyContain(row => row.IsSessionRef && !row.Delete && row.Message == "initial");

            form.FindControl<NumericUpDown>("olderThanDays")!.Value = 0;
            await RefreshObsoleteBranchesAsync(form);
            branchesGrid.Items.Cast<Branch>().Should().OnlyContain(row => row.Delete);

            string lockFile = Path.Combine(module.WorkingDir, ".git", "refs", "agents", "a", "blocked.lock");
            File.WriteAllText(lockFile, string.Empty);
            await DeleteSelectedBranchesAsync(form);

            string refs = module.GitExecutable.GetOutput("for-each-ref --format=%(refname)");
            refs.Should().Contain(blockedRef).And.Contain(ignoredRef).And.NotContain(removableRef);
            form.HasDeletedBranch.Should().BeTrue();
            commands.RepoChangedNotifier.Received(1).Notify();
            branchesGrid.Items.Cast<Branch>().Should().ContainSingle().Which.Name.Should().Be(blockedRef);
            messageBoxHost.Messages.Should().SatisfyRespectively(
                confirmation => confirmation.Should().Contain("2 of them are agentic session refs."),
                failure => failure.Should().Contain(blockedRef + ":").And.Contain("blocked.lock"));
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Branch_scan_should_show_the_selected_branch_metadata_when_a_tag_has_the_same_name(bool remote)
    {
        GitModule module = CreateRepository();
        ObjectId tagCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m branch-metadata").Should().BeTrue();
        string branchName = remote ? "origin/alpha" : "alpha";
        string fullBranchName = remote ? "refs/remotes/origin/alpha" : "refs/heads/alpha";
        if (remote)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", _workingDirectory }).Should().BeTrue();
        }

        module.GitExecutable.RunCommand(new GitArgumentBuilder("update-ref") { fullBranchName, "HEAD" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("tag") { branchName, tagCommit }).Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: remote,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: $"^{branchName}$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);

        await RefreshObsoleteBranchesAsync(form);

        Branch branch = form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>().Should().ContainSingle().Subject;
        branch.Name.Should().Be(branchName);
        branch.Message.Should().Be("branch-metadata");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Remote_branch_search_should_omit_tracking_refs_owned_by_overlapping_remote_names(bool overlapping)
    {
        GitModule module = CreateRepository();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "team/review", _workingDirectory.Quote() }).Should().BeTrue();
        if (overlapping)
        {
            module.SetSetting("remote.team.url", _workingDirectory);
            module.SetSetting("remote.team.fetch", "+refs/heads/*:refs/remotes/team/*");
        }

        module.GitExecutable.RunCommand("update-ref refs/remotes/team/review/topic HEAD").Should().BeTrue();
        module.GitExecutable.RunCommand("update-ref refs/remotes/team/unique HEAD").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: true,
            remoteName: overlapping ? "team" : "team/review",
            userRegexToFilterBranchesFlag: false,
            regexFilter: string.Empty,
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);

        await RefreshObsoleteBranchesAsync(form);

        form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>()
            .Select(branch => branch.Name).Should().Equal(overlapping ? "team/unique" : "team/review/topic");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Deleting_a_remote_branch_should_leave_a_tag_with_the_same_name(bool branchExists)
    {
        GitModule module = CreateRepository();
        string remotePath = Path.Combine(_workingDirectory, "remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", remotePath.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", remotePath.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("push origin HEAD:refs/tags/alpha").Should().BeTrue();
        if (branchExists)
        {
            module.GitExecutable.RunCommand("push origin HEAD:refs/heads/alpha").Should().BeTrue();
        }
        else
        {
            module.GitExecutable.RunCommand("update-ref refs/remotes/origin/alpha HEAD").Should().BeTrue();
        }

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: true,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: false,
            regexFilter: string.Empty,
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = new StubMessageBoxHost();

        try
        {
            using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
            LoadSettings(form);
            await RefreshObsoleteBranchesAsync(form);
            form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>()
                .Should().ContainSingle().Which.Name.Should().Be("origin/alpha");

            await DeleteSelectedBranchesAsync(form);

            module.GitExecutable.GetOutput("ls-remote --refs origin refs/heads/alpha").Should().BeNullOrWhiteSpace();
            module.GitExecutable.GetOutput("ls-remote --refs origin refs/tags/alpha").Should().Contain("refs/tags/alpha");
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }
    }

    [AvaloniaTest]
    [TestCase("trunk", false)]
    [TestCase("refs/heads/trunk", false)]
    [TestCase("refs/tags/trunk", true)]
    public async Task Branch_search_should_use_the_exact_merge_reference(string reference, bool includesUnmerged)
    {
        GitModule module = CreateRepository();
        module.GitExecutable.RunCommand("switch --quiet --create unmerged").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m unmerged-tip").Should().BeTrue();
        module.GitExecutable.RunCommand("tag --no-sign trunk").Should().BeTrue();
        module.GitExecutable.RunCommand("switch --quiet trunk").Should().BeTrue();
        module.GetSelectedBranch().Should().Be("trunk");

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: reference,
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(alpha|unmerged)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);

        await RefreshObsoleteBranchesAsync(form);

        form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>().Select(branch => branch.Name)
            .Should().BeEquivalentTo(includesUnmerged ? new[] { "alpha", "unmerged" } : ["alpha"]);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Branch_cleanup_should_keep_the_remote_shown_before_confirmation()
    {
        GitModule module = CreateRepository();
        string origin = Path.Combine(_workingDirectory, "first.git");
        string next = Path.Combine(_workingDirectory, "next.git");
        AddRemote("origin", origin);
        AddRemote("next", next);
        module.GitExecutable.RunCommand("branch origin/topic").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: true,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^origin/topic$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);
        await RefreshObsoleteBranchesAsync(form);
        form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>().Should().ContainSingle().Which.Name.Should().Be("origin/topic");

        WinFormsShims.IMessageBoxHost? previousHost = TryGetMessageBoxHost();
        StubMessageBoxHost messages = new()
        {
            OnConfirmation = message =>
            {
                if (message?.Contains("selected branches", StringComparison.Ordinal) == true)
                {
                    form.FindControl<TextBox>("_NO_TRANSLATE_Remote")!.Text = "next";
                }
            },
        };
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            await DeleteSelectedBranchesAsync(form);

            module.GitExecutable.Execute("show-ref --quiet --verify refs/heads/origin/topic", throwOnErrorExit: false)
                .ExitedSuccessfully.Should().BeTrue();
            module.GitExecutable.GetOutput("ls-remote --refs origin refs/heads/topic").Should().BeNullOrWhiteSpace();
            module.GitExecutable.GetOutput("ls-remote --refs next refs/heads/topic").Should().Contain("refs/heads/topic");
            messages.Messages.Should().Contain(message => message.Contains("'origin'", StringComparison.Ordinal));
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }

        void AddRemote(string name, string path)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", path.Quote() }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", name, path.Quote() }).Should().BeTrue();
            module.GitExecutable.RunCommand($"push --quiet {name} HEAD:refs/heads/topic").Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Branch_cleanup_should_preserve_a_remote_branch_that_advanced_after_the_scan(bool advanceDuringScan)
    {
        GitModule module = CreateRepository();
        string remote = Path.Combine(_workingDirectory, "remote.git");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "--bare", remote.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", remote.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand("push --quiet origin HEAD:refs/heads/topic").Should().BeTrue();
        ObjectId reviewedTip = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("switch --quiet --create advanced").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m advanced-tip").Should().BeTrue();
        ObjectId newTip = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("switch --quiet trunk").Should().BeTrue();

        IGitModule branchQueryModule = module;
        if (advanceDuringScan)
        {
            int executableReads = 0;
            branchQueryModule = Substitute.For<IGitModule>();
            branchQueryModule.GetRemoteNames().Returns(module.GetRemoteNames());
            branchQueryModule.GitExecutable.Returns(_ =>
            {
                if (Interlocked.Increment(ref executableReads) == 2)
                {
                    AdvanceRemoteBranch();
                }

                return module.GitExecutable;
            });
        }

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: true,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^origin/topic$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, branchQueryModule, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);
        module.RevParse("refs/remotes/origin/topic").Should().Be(reviewedTip);

        await RefreshObsoleteBranchesAsync(form);

        Branch row = form.FindControl<ListBox>("BranchesGrid")!.Items.OfType<Branch>().Should().ContainSingle().Which;
        row.Name.Should().Be("origin/topic");
        row.Message.Should().Be("initial");
        if (!advanceDuringScan)
        {
            AdvanceRemoteBranch();
        }

        module.RevParse("refs/remotes/origin/topic").Should().Be(newTip);
        WinFormsShims.IMessageBoxHost? previousHost = TryGetMessageBoxHost();
        StubMessageBoxHost messages = new();
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            await DeleteSelectedBranchesAsync(form);

            module.GitExecutable.GetOutput("ls-remote --refs origin refs/heads/topic").Should().Contain(newTip.ToString());
            form.HasDeletedBranch.Should().BeFalse();
            commands.RepoChangedNotifier.DidNotReceive().Notify();
            messages.Messages.Should().HaveCount(3);
            messages.Messages[2].Should().Contain("refs/heads/topic");
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }

        void AdvanceRemoteBranch()
        {
            module.GitExecutable.RunCommand("push --quiet origin refs/heads/advanced:refs/heads/topic").Should().BeTrue();
        }
    }

    [AvaloniaTest]
    public async Task Changing_the_branch_filter_should_clear_results_and_show_the_original_search_prompt()
    {
        GitModule module = CreateRepository();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^(zeta|alpha)$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, module, commands, Substitute.For<IGitPlugin>());
        form.Show();
        try
        {
            ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;
            await WaitForResultsAsync(grid);

            form.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Control row = grid.ContainerFromIndex(0) ?? throw new AssertionException("The first branch row was not realized.");
            CheckBox delete = row.GetVisualDescendants().OfType<CheckBox>().Single();
            CheckBox header = form.FindControl<CheckBox>("checkBoxHeaderCell")!;
            delete.IsChecked = false;
            header.IsChecked.Should().BeFalse();
            form.FindControl<TextBlock>("lblStatus")!.Text.Should().Be("1/2 branches selected.");
            header.IsChecked = true;
            grid.Items.Cast<Branch>().Should().OnlyContain(branch => branch.Delete);

            form.FindControl<CheckBox>("useRegexCaseInsensitive")!.IsChecked = true;

            grid.Items.Should().BeEmpty();
            form.FindControl<TextBlock>("lblStatus")!.Text.Should().Be("Press 'Search branches' to search for branches to delete.");
        }
        finally
        {
            form.Close();
        }

        static async Task WaitForResultsAsync(ListBox grid)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            while (grid.Items.Count != 2)
            {
                await Task.Delay(20, timeout.Token);
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Changing_the_branch_filter_should_discard_a_search_using_the_previous_filter(bool restartBeforeOldSearchFinishes)
    {
        GitModule module = CreateRepository();
        using ManualResetEventSlim releaseSearch = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource searchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int executableReads = 0;
        IGitModule branchQueryModule = Substitute.For<IGitModule>();
        branchQueryModule.GitExecutable.Returns(_ =>
        {
            if (Interlocked.Increment(ref executableReads) == 1)
            {
                searchStarted.TrySetResult();
                releaseSearch.Wait(timeout.Token);
            }

            return module.GitExecutable;
        });
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        DeleteUnusedBranchesFormSettings settings = new(
            daysOlderThan: 0,
            mergedInBranch: "HEAD",
            removeDeleteRemoteBranchesFromFlag: false,
            remoteName: "origin",
            userRegexToFilterBranchesFlag: true,
            regexFilter: "^alpha$",
            regexCaseInsensitiveFlag: false,
            regexInvertedFlag: false,
            includeUnmergedBranchesFlag: false,
            includeSessionRefsFlag: false);
        using DeleteUnusedBranchesForm form = new(settings, branchQueryModule, commands, Substitute.For<IGitPlugin>());
        LoadSettings(form);
        ListBox grid = form.FindControl<ListBox>("BranchesGrid")!;

        Task previousSearch = RefreshObsoleteBranchesAsync(form);
        try
        {
            await searchStarted.Task.WaitAsync(timeout.Token);
            if (restartBeforeOldSearchFinishes)
            {
                form.FindControl<TextBox>("regexFilter")!.Text = "^(alpha|zeta)$";
                await RefreshObsoleteBranchesAsync(form).WaitAsync(timeout.Token);
            }
            else
            {
                form.FindControl<CheckBox>("useRegexFilter")!.IsChecked = false;
            }
        }
        finally
        {
            releaseSearch.Set();
            await previousSearch.WaitAsync(timeout.Token);
        }

        if (!restartBeforeOldSearchFinishes)
        {
            grid.Items.Should().BeEmpty();
            form.FindControl<TextBlock>("lblStatus")!.Text.Should().Be("Press 'Search branches' to search for branches to delete.");

            await RefreshObsoleteBranchesAsync(form).WaitAsync(timeout.Token);
        }

        grid.Items.OfType<Branch>().Select(branch => branch.Name).Should().BeEquivalentTo("alpha", "zeta");
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadSettings")]
    private static extern void LoadSettings(DeleteUnusedBranchesForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RefreshObsoleteBranchesAsync")]
    private static extern Task RefreshObsoleteBranchesAsync(DeleteUnusedBranchesForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SortBy")]
    private static extern void SortBy(DeleteUnusedBranchesForm form, string column);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DeleteSelectedBranchesAsync")]
    private static extern Task DeleteSelectedBranchesAsync(DeleteUnusedBranchesForm form);

    // parity-scaffolding: Waits for the native button's owned operation without bypassing the UI route.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_operations")]
    private static extern ref readonly TaskManager DeleteOperations(DeleteUnusedBranchesForm form);

    private GitModule CreateRepository()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "trunk" }).Should().BeTrue();
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        File.WriteAllText(Path.Combine(_workingDirectory, "readme.txt"), "hello\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "readme.txt" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "zeta" }).Should().BeTrue();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "alpha" }).Should().BeTrue();
        return module;
    }

    private static WinFormsShims.IMessageBoxHost? TryGetMessageBoxHost()
    {
        try
        {
            return WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public Action<string?>? OnConfirmation { get; init; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            if (buttons != WinFormsShims.MessageBoxButtons.YesNo)
            {
                return WinFormsShims.DialogResult.OK;
            }

            OnConfirmation?.Invoke(text);
            return WinFormsShims.DialogResult.Yes;
        }
    }
}
