using System.ComponentModel.Design;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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
using GitUI.HelperDialogs;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ReflogTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private TranslationTestScope _translationScope = null!;

    [SetUp]
    public void SetUp()
    {
        _translationScope = new TranslationTestScope("");
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _serviceContainer = new ServiceContainer();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        System.IO.Abstractions.FileSystem fileSystem = new();
        _serviceContainer.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        _serviceContainer.AddService<IGitDirectoryResolver>(new GitDirectoryResolver(fileSystem));
        GitCommands.ServiceContainerRegistry.RegisterServices(_serviceContainer);

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.ReflogTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        _translationScope.Dispose();
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormReflog_should_construct_with_the_original_grid_and_available_actions()
    {
        FormReflog form = new();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();

        accessor.Branches.Should().NotBeNull();
        accessor.Reflog.Should().NotBeNull();
        accessor.Copy.IsEnabled.Should().BeFalse();
        accessor.CreateBranch.IsEnabled.Should().BeFalse();
        accessor.Reset.IsVisible.Should().BeTrue();
        accessor.Reset.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormReflog_should_parse_only_complete_native_reflog_rows()
    {
        ObjectId first = ObjectId.Parse("1111111111111111111111111111111111111111");
        ObjectId second = ObjectId.Parse("2222222222222222222222222222222222222222");
        string output = $"{first} HEAD@{{0}}: commit: second\n{first} HEAD@{{2}}: \ninvalid row\n{second} HEAD@{{1}}: checkout: moving from feature to main\n";

        IReadOnlyList<RefLine> rows = FormReflogTestSupport.Accessor.Parse(output);

        rows.Should().HaveCount(2);
        rows[0].Sha.Should().Be(first);
        rows[0].Ref.Should().Be("HEAD@{0}");
        rows[0].Action.Should().Be("commit: second");
        rows[1].Sha.Should().Be(second);
        rows[1].Action.Should().Be("checkout: moving from feature to main");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormReflog_should_create_a_branch_at_the_selected_entry_without_checking_it_out()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        _serviceContainer.AddService<IRepositoryDescriptionProvider>(
            new RepositoryDescriptionProvider(_serviceContainer.GetRequiredService<IGitDirectoryResolver>()));
        GitUI.ServiceContainerRegistry.RegisterServices(_serviceContainer);
        GitModule module = CreateRepositoryWithTwoCommits();
        ObjectId originalHead = module.GetCurrentCheckout();
        ObjectId source = module.GetRevision(originalHead, shortFormat: true, loadRefs: false).FirstParentId;
        string originalBranch = module.GetSelectedBranch();
        const string newBranch = "restored-from-reflog";
        using FormReflog form = new(new GitUICommands(_serviceContainer, module));
        (bool? Checkout, bool ChooseRevision, bool CreateOrphan, ObjectId Revision)? displayedOptions = null;
        Exception? dialogFailure = null;
        FormCreateBranch? branchDialog = null;
        FormProcess? processDialog = null;
        DispatcherTimer deadline = new() { Interval = TimeSpan.FromSeconds(20) };
        deadline.Tick += (_, _) =>
        {
            deadline.Stop();
            dialogFailure = new TimeoutException(processDialog?.GetOutputString() ?? "The branch dialog did not finish.");
            if (processDialog?.FindControl<Button>("Abort") is { IsEnabled: true } abort)
            {
                abort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            processDialog?.Close();
            branchDialog?.Close();
        };
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processDialog = process;
            }

            if (window is FormCreateBranch branch)
            {
                branchDialog = branch;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        CommitPickerSmallControl picker = branch.FindControl<CommitPickerSmallControl>("commitPicker")!;
                        displayedOptions = (
                            branch.FindControl<CheckBox>("chkCheckoutAfterCreate")!.IsChecked,
                            picker.IsEnabled,
                            branch.FindControl<Control>("grpOrphan")!.IsEnabled,
                            picker.SelectedObjectId);
                        branch.FindControl<TextBox>("BranchNameTextBox")!.Text = newBranch;
                        branch.FindControl<Button>("cmdOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception exception)
                    {
                        dialogFailure = exception;
                    }
                    finally
                    {
                        branch.Close();
                    }
                });
            }
        });

        try
        {
            form.Show();
            FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.RefLines.Any(row => row.Sha == source));
            accessor.Reflog.SelectedItem = accessor.RefLines.First(row => row.Sha == source);
            accessor.Copy.IsEnabled.Should().BeTrue();
            accessor.CreateBranch.IsEnabled.Should().BeTrue();

            deadline.Start();
            accessor.CreateBranch.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            dialogFailure.Should().BeNull();
            (bool? Checkout, bool ChooseRevision, bool CreateOrphan, ObjectId Revision) options =
                displayedOptions ?? throw new AssertionException("The selected reflog entry should open Create Branch.");
            module.RevParse($"refs/heads/{newBranch}").Should().Be(source);
            module.GetSelectedBranch().Should().Be(originalBranch);
            module.GetCurrentCheckout().Should().Be(originalHead);
            File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).Should().Be("firstsecond");
            options.Checkout.Should().BeFalse();
            options.ChooseRevision.Should().BeFalse();
            options.CreateOrphan.Should().BeFalse();
            options.Revision.Should().Be(source);
        }
        finally
        {
            deadline.Stop();
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormReflog_should_warn_before_resetting_a_dirty_checked_out_branch()
    {
        StubMessageBoxHost messageBoxes = new() { Result = WinFormsShims.DialogResult.No };
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxes;
        ObjectId objectId = ObjectId.Parse("1111111111111111111111111111111111111111");
        IGitModule module = Substitute.For<IGitModule>();
        module.IsDirtyDir().Returns(true);
        module.GetSelectedBranch().Returns("main");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormReflog form = new(commands);
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        RefLine refLine = new(objectId, "HEAD@{0}", "commit: second");
        accessor.SetRefLines([refLine], refLine);
        accessor.SetRepositoryState(isDirtyDir: true, "main");

        accessor.Reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        accessor.DirtyWorkingDirectory.IsVisible.Should().BeTrue();
        accessor.Reset.IsEnabled.Should().BeTrue();
        accessor.ResetType.Should().Be(FormResetCurrentBranch.ResetType.Soft);
        messageBoxes.Messages.Should().ContainSingle().Which.Should().Be(
            "You have changes in your working directory that could be lost.\n\nDo you want to continue?");
        commands.DidNotReceive().DoActionOnRepo(Arg.Any<Func<bool>>());
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("switch")]
    [TestCase("close")]
    public async Task FormReflog_should_open_only_the_reset_approved_for_the_current_checkout(string action)
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        string originalBranch = module.GetSelectedBranch();
        module.GitExecutable.RunCommand("branch other").Should().BeTrue();
        ObjectId head = module.GetCurrentCheckout();
        string path = Path.Combine(_workingDirectory, "tracked.txt");
        File.AppendAllText(path, "unsaved");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        WinFormsShims.IMessageBoxHost? previousHost = GetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(new ClassicDesktopStyleApplicationLifetime());
        using FormReflog form = new(commands);
        try
        {
            form.Show();
            FormReflogTestSupport.Accessor controls = form.GetTestAccessor();
            await WaitUntilAsync(() => controls.RefLines.Count >= 2);
            controls.Reflog.SelectedItem = controls.RefLines[1];
            int confirmations = 0;
            using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
            {
                confirmations++;
                if (action == "switch")
                {
                    module.GitExecutable.RunCommand("checkout --quiet other").Should().BeTrue();
                }

                dialog.AnswerMessageBox(accept: true);
                if (action == "close")
                {
                    form.Close();
                }
            });

            controls.Reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            confirmations.Should().Be(1);
            form.IsVisible.Should().Be(action != "close");
            commands.DidNotReceive().DoActionOnRepo(Arg.Any<Func<bool>>());
            module.GetSelectedBranch().Should().Be(action == "switch" ? "other" : originalBranch);
            module.GetCurrentCheckout().Should().Be(head);
            File.ReadAllText(path).Should().Be("firstsecondunsaved");
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormReflog_should_recheck_the_working_copy_before_offering_a_reset(bool detach)
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        StubMessageBoxHost messageBoxes = new() { Result = WinFormsShims.DialogResult.No };
        WinFormsShims.IMessageBoxHost? previousHost = GetMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxes;
        using FormReflog form = new(commands);
        try
        {
            form.Show();
            FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.RefLines.Count >= 2);
            accessor.Reflog.SelectedItem = accessor.RefLines[1];
            accessor.Reset.IsEnabled.Should().BeTrue();
            accessor.DirtyWorkingDirectory.IsVisible.Should().BeFalse();
            accessor.ResetType.Should().Be(FormResetCurrentBranch.ResetType.Hard);

            ObjectId originalHead = module.GetCurrentCheckout();
            string path = Path.Combine(_workingDirectory, "tracked.txt");
            if (detach)
            {
                module.GitExecutable.RunCommand("checkout --quiet --detach").Should().BeTrue();
                module.GetSelectedBranch().Should().Be(DetachedHeadParser.DetachedBranch);
            }
            else
            {
                File.AppendAllText(path, "unsaved");
                module.IsDirtyDir().Should().BeTrue();
            }

            accessor.Reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            if (detach)
            {
                accessor.Reset.IsEnabled.Should().BeFalse();
                messageBoxes.Messages.Should().BeEmpty();
            }
            else
            {
                accessor.DirtyWorkingDirectory.IsVisible.Should().BeTrue();
                accessor.ResetType.Should().Be(FormResetCurrentBranch.ResetType.Soft);
                messageBoxes.Messages.Should().ContainSingle().Which.Should().Contain("could be lost");
                File.ReadAllText(path).Should().Be("firstsecondunsaved");
            }

            commands.DidNotReceive().DoActionOnRepo(Arg.Any<Func<bool>>());
            module.GetCurrentCheckout().Should().Be(originalHead);
        }
        finally
        {
            form.Close();
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }
    }

    [AvaloniaTest]
    public void FormReflog_should_default_a_clean_reset_to_hard_and_disable_detached_head()
    {
        FormReflog form = new();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        RefLine refLine = new(ObjectId.Random(), "HEAD@{0}", "commit: second");
        accessor.SetRefLines([refLine], refLine);

        accessor.SetRepositoryState(isDirtyDir: false, "main");

        accessor.DirtyWorkingDirectory.IsVisible.Should().BeFalse();
        accessor.Reset.IsEnabled.Should().BeTrue();
        accessor.ResetType.Should().Be(FormResetCurrentBranch.ResetType.Hard);

        accessor.SetRepositoryState(isDirtyDir: false, DetachedHeadParser.DetachedBranch);
        accessor.Reset.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(MouseButton.Left)]
    [TestCase(MouseButton.Middle)]
    [TestCase(MouseButton.Right)]
    public void FormReflog_should_open_the_commit_menu_on_a_grid_click(MouseButton button)
    {
        RefLine first = new(ObjectId.Parse("1111111111111111111111111111111111111111"), "HEAD@{0}", "second");
        RefLine second = new(ObjectId.Parse("2222222222222222222222222222222222222222"), "HEAD@{1}", "initial");
        using FormReflog form = new();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetRefLines([first, second], first);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Control row = accessor.Reflog.ContainerFromIndex(1)!;
            Point position = row.TranslatePoint(new Rect(row.Bounds.Size).Center, form)!.Value;
            form.MouseMove(position);
            form.MouseDown(position, button);
            form.MouseUp(position, button);
            Dispatcher.UIThread.RunJobs();

            accessor.Reflog.ContextMenu!.IsOpen.Should().BeTrue();
            accessor.Reflog.SelectedItem.Should().BeSameAs(second);
            accessor.CreateBranch.IsEffectivelyEnabled.Should().BeTrue();
        }
        finally
        {
            accessor.Reflog.ContextMenu!.Close();
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormReflog_should_sort_headers_in_both_directions_and_keep_selection()
    {
        RefLine first = new(ObjectId.Parse("1111111111111111111111111111111111111111"), "HEAD@{2}", "third");
        RefLine second = new(ObjectId.Parse("2222222222222222222222222222222222222222"), "HEAD@{0}", "first");
        RefLine third = new(ObjectId.Parse("3333333333333333333333333333333333333333"), "HEAD@{1}", "second");
        using FormReflog form = new();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.SetRefLines([first, second, third], third);

        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Border[] rowHeaders = accessor.Reflog.GetVisualDescendants().OfType<Border>()
                .Where(item => item.Classes.Contains("gitextensions-grid-row-header")).ToArray();
            rowHeaders.Should().HaveCount(3);
            rowHeaders.Should().OnlyContain(item => item.Bounds.Width == 41);
            rowHeaders.Where(item => item.Child!.IsVisible).Should().ContainSingle().Which.DataContext.Should().BeSameAs(third);
            Control header = form.FindControl<Control>("Ref")!;
            Point position = header.TranslatePoint(new Rect(header.Bounds.Size).Center, form)!.Value;

            ClickHeader(MouseButton.Right);
            accessor.RefLines.Select(refLine => refLine.Ref).Should().Equal("HEAD@{2}", "HEAD@{0}", "HEAD@{1}");

            ClickHeader(MouseButton.Left);
            PathIcon glyph = ((Grid)header.Parent!).Children.OfType<PathIcon>().Single();
            Grid.GetColumn(glyph).Should().Be(2);
            var ascending = glyph.Data;
            accessor.RefLines.Select(refLine => refLine.Ref).Should().Equal("HEAD@{0}", "HEAD@{1}", "HEAD@{2}");
            accessor.Reflog.SelectedItem.Should().BeSameAs(third);

            ClickHeader(MouseButton.Left);
            glyph.Data.Should().NotBeSameAs(ascending);
            accessor.RefLines.Select(refLine => refLine.Ref).Should().Equal("HEAD@{2}", "HEAD@{1}", "HEAD@{0}");
            accessor.Reflog.SelectedItem.Should().BeSameAs(third);

            void ClickHeader(MouseButton button)
            {
                form.MouseDown(position, button);
                form.MouseUp(position, button);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormReflog_should_use_the_existing_translation_keys_once()
    {
        FormReflog form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormReflog), "$this", "Text", "Reflog");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "Action", "HeaderText", "Action");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "Ref", "HeaderText", "Ref");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "Sha", "HeaderText", "SHA-1");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "_continueResetCurrentBranchCaptionText", "Text", "Changes not committed...");
        translation.Received(1).AddTranslationItem(
            nameof(FormReflog),
            "_continueResetCurrentBranchEvenWithChangesText",
            "Text",
            "You have changes in your working directory that could be lost.\n\nDo you want to continue?");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "copySha1ToolStripMenuItem", "Text", "Copy SHA-1");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "createABranchOnThisCommitToolStripMenuItem", "Text", "Create a branch on this commit...");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "label1", "Text", "Display reflog for:");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "label2", "Text", "Reference:");
        translation.Received(1).AddTranslationItem(
            nameof(FormReflog),
            "lblDirtyWorkingDirectory",
            "Text",
            "Warning: you've got changes in your working directory that could be lost if you want to reset the current branch to another commit.\nStash them before if you don't want to lose them.");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "linkCurrentBranch", "Text", "(Current branch name)");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "linkHead", "Text", "HEAD");
        translation.Received(1).AddTranslationItem(nameof(FormReflog), "resetCurrentBranchOnThisCommitToolStripMenuItem", "Text", "Reset current branch to this commit...");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public async Task FormReflog_should_load_head_and_named_references_from_a_real_repository()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormReflog form = new(commands);
        try
        {
            form.Show();
            FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();

            await WaitUntilAsync(() => accessor.RefLines.Count >= 2);

            accessor.Branches.Items.Cast<string>().Should().Contain(["HEAD", module.GetSelectedBranch()]);
            accessor.RefLines[0].Sha.Should().Be(module.GetCurrentCheckout());
            accessor.RefLines.Should().OnlyContain(refLine => !string.IsNullOrWhiteSpace(refLine.Action));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormReflog_should_load_the_selected_local_or_remote_ref_with_the_same_display_name()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        ObjectId localTip = module.GetCurrentCheckout();
        ObjectId remoteTip = module.GetRevision(localTip, shortFormat: true, loadRefs: false).FirstParentId;
        const string branchName = "origin/topic";
        const string localRef = $"refs/heads/{branchName}";
        const string remoteRef = $"refs/remotes/{branchName}";
        module.GitExecutable.RunCommand("remote add origin .").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref --create-reflog -m local-update {localRef} {localTip}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref --create-reflog -m remote-update {remoteRef} {remoteTip}").Should().BeTrue();
        module.GitExecutable.RunCommand($"switch --quiet {branchName}").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormReflog form = new(commands);
        form.Show();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        await WaitUntilAsync(() => accessor.Branches.IsEnabled && accessor.RefLines.Count >= 2);

        string[] choices = accessor.Branches.Items.Cast<string>().ToArray();
        int[] matches = Enumerable.Range(0, choices.Length)
            .Where(index => choices[index].EndsWith(branchName, StringComparison.Ordinal)).ToArray();
        matches.Should().HaveCount(2);
        accessor.Branches.SelectedIndex = matches[1];
        await WaitUntilAsync(() => accessor.Branches.IsEnabled);
        accessor.RefLines.Should().ContainSingle().Which.Sha.Should().Be(remoteTip);

        form.FindControl<HyperlinkButton>("linkCurrentBranch")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => accessor.Branches.IsEnabled);
        accessor.RefLines.Should().ContainSingle().Which.Sha.Should().Be(localTip);
        accessor.Branches.SelectedIndex.Should().Be(matches[0]);
        choices[matches[0]].Should().Be(localRef);
        choices[matches[1]].Should().Be(remoteRef);
    }

    [AvaloniaTest]
    public async Task FormReflog_should_omit_an_actual_entry_without_an_action_message()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        ObjectId tip = module.GetCurrentCheckout();
        const string branchName = "branch-without-a-message";
        module.GitExecutable.RunCommand($"update-ref --create-reflog refs/heads/{branchName} {tip}").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormReflog form = new(commands);
        form.Show();
        FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
        await WaitUntilAsync(() => accessor.Branches.IsEnabled && accessor.RefLines.Count >= 2);

        accessor.Branches.SelectedItem = branchName;
        await WaitUntilAsync(() => accessor.Branches.IsEnabled);
        module.GitExecutable.GetOutput($"reflog --no-abbrev {branchName}")
            .Should().Contain($"{tip} {branchName}@{{0}}: ");
        accessor.RefLines.Should().BeEmpty();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormReflog_should_recover_when_a_listed_branch_disappears()
    {
        GitModule module = CreateRepositoryWithTwoCommits();
        ObjectId tip = module.GetCurrentCheckout();
        const string branchName = "removed-after-open";
        const string reference = $"refs/heads/{branchName}";
        module.GitExecutable.RunCommand($"update-ref --create-reflog -m branch-update {reference} {tip}").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormReflog form = new(commands);
        StubMessageBoxHost messages = new();
        WinFormsShims.IMessageBoxHost? previousHost = GetMessageBoxHost();
        Exception? unhandled = null;
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        WinFormsShims.Application.ThreadException += Report;
        try
        {
            form.Show();
            FormReflogTestSupport.Accessor accessor = form.GetTestAccessor();
            await WaitUntilAsync(() => accessor.Branches.IsEnabled && accessor.RefLines.Count >= 2);

            module.GitExecutable.RunCommand($"update-ref -d {reference}").Should().BeTrue();
            accessor.Branches.SelectedItem = branchName;
            await WaitUntilAsync(() => unhandled is not null || messages.Messages.Count != 0);

            accessor.Branches.IsEnabled.Should().BeTrue();
            accessor.RefLines.Should().BeEmpty();
            unhandled.Should().BeNull();
            messages.Messages.Should().ContainSingle().Which.Should().Contain(reference);

            accessor.Branches.SelectedItem = "HEAD";
            await WaitUntilAsync(() => accessor.Branches.IsEnabled && accessor.RefLines.Count >= 2);
            accessor.RefLines[0].Sha.Should().Be(tip);
        }
        finally
        {
            WinFormsShims.Application.ThreadException -= Report;
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }

        void Report(object? sender, System.Threading.ThreadExceptionEventArgs args)
            => unhandled = args.Exception;
    }

    private static WinFormsShims.IMessageBoxHost? GetMessageBoxHost()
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

    private GitModule CreateRepositoryWithTwoCommits()
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");
        string fileName = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(fileName, "first");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        File.AppendAllText(fileName, "second");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-am", "second" });
        return module;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("Timed out waiting for the reflog dialog to load.");
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];
        public WinFormsShims.DialogResult Result { get; set; }
        public Func<WinFormsShims.DialogResult>? Respond { get; set; }

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return Respond?.Invoke() ?? Result;
        }
    }
}
