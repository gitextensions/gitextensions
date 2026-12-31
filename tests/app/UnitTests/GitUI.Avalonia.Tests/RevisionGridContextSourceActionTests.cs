using System.ComponentModel.Design;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Git;
using GitUI;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.UserControls.RevisionGrid;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

/// <summary>
///  Exercises source revision-context gates and their actual routed menu consumers.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("P8.6i.126")]
public sealed class RevisionGridContextSourceActionTests
{
    private static readonly FieldInfo CachedTools = typeof(CustomDiffMergeToolCache).GetField("_tools", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(typeof(CustomDiffMergeToolCache).FullName, "_tools");
    private JoinableTaskContext? _previousContext;
    private JoinableTaskContext _context = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        _previousContext = ThreadHelper.HasJoinableTaskContext ? ThreadHelper.JoinableTaskContext : null;
        _context = new JoinableTaskContext(Thread.CurrentThread, SynchronizationContext.Current);
        ThreadHelper.JoinableTaskContext = _context;
    }

    [TearDown]
    public async Task TearDown()
    {
        try
        {
            Dispatcher.UIThread.RunJobs();
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = _previousContext!;
            _context.Dispose();
        }
    }

    [AvaloniaTest]
    public void ContextMenuOpening_should_refresh_a_new_selection_only_when_requested()
    {
        using GridFixture fixture = new(bare: false, count: 2);
        int menuChanges = 0;
        fixture.Grid.MenuCommands.MenuChanged += (_, _) => menuChanges++;

        fixture.Grid.SetSelectedRevision(fixture.Revisions[0].ObjectId).Should().BeTrue();
        fixture.Grid.GetSelectedRevisions().Should().Equal(fixture.Revisions[0]);
        menuChanges.Should().Be(0);

        fixture.OpenContextMenu();
        fixture.Grid.GetSelectedRevisions().Should().Equal(fixture.Revisions[1]);
        fixture.AssertMenu("createTagToolStripMenuItem", true);
        menuChanges.Should().Be(1);
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    public void ContextMenuOpening_should_gate_commit_actions_by_the_clicked_revision_and_Git_version(bool artificial, bool supportsAmend)
    {
        GitRevision index = new(ObjectId.IndexId) { Subject = "Index", Refs = [] };
        GitRevision commit = new(ObjectId.Parse(new string('a', 40))) { Subject = "Commit", Refs = [] };
        commit.IsArtificial.Should().BeFalse();
        using GridFixture fixture = new(bare: false, revisions: artificial ? [commit, index] : [index, commit]);
        fixture.Module.GitVersion.SupportAmendCommits.Returns(supportsAmend);

        fixture.OpenContextMenu();

        fixture.Grid.GetSelectedRevisions().Should().Equal(fixture.Revisions.Reverse());
        fixture.Grid.LatestSelectedRevision.Should().BeSameAs(fixture.Revisions[^1]);
        fixture.AssertMenu("revertCommitToolStripMenuItem", !artificial);
        fixture.AssertMenu("cherryPickCommitToolStripMenuItem", !artificial);
        fixture.AssertMenu("archiveRevisionToolStripMenuItem", !artificial);
        fixture.AssertMenu("amendCommitToolStripMenuItem", !artificial && supportsAmend);
    }

    [AvaloniaTest]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void ArchiveRevisionToolStripMenuItemClick_should_validate_the_selection_after_opening(int count)
    {
        using TranslationTestScope translation = new("");
        using GridFixture fixture = new(bare: false, count: count);
        using IDisposable messages = DialogTestSupport.UseNativeMessageBoxes();
        List<string?> errors = [];
        using IDisposable observer = DialogTestSupport.OnMessageBoxOpened(dialog =>
        {
            errors.AddRange(dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(block => block.Text));
            dialog.Close();
        });

        fixture.OpenContextMenu();
        fixture.AssertMenu("archiveRevisionToolStripMenuItem", true);
        fixture.Item("archiveRevisionToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        if (count > 2)
        {
            errors.Should().Equal("Select only one or two revisions. Abort.");
            fixture.Commands.DidNotReceiveWithAnyArgs().StartArchiveDialog();
        }
        else
        {
            errors.Should().BeEmpty();
            fixture.Commands.Received(1).StartArchiveDialog(Arg.Any<WinFormsShims.IWin32Window?>(),
                fixture.Revisions[^1], count == 2 ? fixture.Revisions[0] : null);
        }
    }

    [AvaloniaTest]
    [TestCase("commit", false)]
    [TestCase("stash", false)]
    [TestCase("autostash", false)]
    [TestCase("commit", true)]
    [TestCase("stash", true)]
    [TestCase("autostash", true)]
    public void Stash_context_should_preserve_source_apply_pop_and_drop_gates(string kind, bool bare)
    {
        using GridFixture fixture = new(bare, kind);
        fixture.OpenContextMenu();

        bool stash = kind == "stash";
        bool canApply = !bare && (kind is "stash" or "autostash");
        fixture.AssertMenu("applyStashToolStripMenuItem", canApply);
        fixture.AssertMenu("popStashToolStripMenuItem", !bare && stash);
        fixture.AssertMenu("dropStashToolStripMenuItem", !bare && stash);
        fixture.Grid.FindControl<Control>("sepStash")!.IsVisible.Should().Be(canApply);
    }

    [AvaloniaTest]
    [TestCase("stash")]
    [TestCase("autostash")]
    public void ApplyStash_should_route_both_source_stash_kinds_to_the_selected_commit(string kind)
    {
        using GridFixture fixture = new(bare: false, kind: kind);
        fixture.OpenContextMenu();
        fixture.AssertMenu("applyStashToolStripMenuItem", true);
        fixture.Item("applyStashToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        fixture.Commands.Received(1).StashApply(Arg.Any<WinFormsShims.IWin32Window>(), fixture.Revisions[0].Guid);
        fixture.Commands.DidNotReceive().StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>());
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Stash_context_pop_and_drop_should_require_the_displayed_object(bool stale)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DontConfirmStashDrop.Value = true;
        using GridFixture fixture = new(bare: false, kind: "stash");
        GitRevision stash = fixture.Revisions[0];
        string selector = stash.ReflogSelector!;
        fixture.Module.RevParse(selector).Returns(stale ? default(ObjectId) : stash.ObjectId);
        fixture.OpenContextMenu();

        fixture.Item("popStashToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        fixture.Item("dropStashToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        fixture.Commands.Received(stale ? 0 : 1).StashPop(Arg.Any<WinFormsShims.IWin32Window>(), selector);
        fixture.Commands.Received(stale ? 0 : 1).StashDrop(Arg.Any<WinFormsShims.IWin32Window>(), selector);
    }

    [AvaloniaTest]
    [TestCase("current", false)]
    [TestCase("local", false)]
    [TestCase("remote", false)]
    [TestCase("tag", false)]
    [TestCase("mixed", false)]
    [TestCase("current", true)]
    [TestCase("local", true)]
    [TestCase("remote", true)]
    [TestCase("tag", true)]
    [TestCase("mixed", true)]
    public void Ref_context_should_retain_bare_repository_safe_actions_and_source_worktree_gates(string refs, bool bare)
    {
        using GridFixture fixture = new(bare, refs: refs);
        fixture.OpenContextMenu();

        bool current = refs is "current" or "mixed";
        bool local = refs is "local" or "mixed";
        bool remote = refs is "remote" or "mixed";
        bool tag = refs is "tag" or "mixed";
        fixture.AssertMenu("renameBranchToolStripMenuItem", current || local);
        fixture.AssertMenu("deleteTagToolStripMenuItem", tag);
        fixture.AssertMenu("tsmiSelectInLeftPanel", true);
        fixture.AssertMenu("createTagToolStripMenuItem", true);
        fixture.AssertMenu("checkoutBranchToolStripMenuItem", !bare && (local || remote));
        fixture.AssertMenu("tsmiPushBranch", !bare && (current || local));
        fixture.AssertMenu("mergeBranchToolStripMenuItem", !bare && (local || remote || tag));
        fixture.AssertMenu("rebaseOnToolStripMenuItem", !bare);
        fixture.AssertMenu("resetCurrentBranchToHereToolStripMenuItem", !bare);
        fixture.AssertMenu("checkoutRevisionToolStripMenuItem", !bare);
        fixture.AssertMenu("createNewBranchToolStripMenuItem", !bare);
        MenuItem deleteBranch = fixture.Item("deleteBranchToolStripMenuItem");
        deleteBranch.IsVisible.Should().Be(current || (!bare && (local || remote)));
        deleteBranch.IsEnabled.Should().Be(!bare && (local || remote));

        string[] branches = refs switch
        {
            "current" => ["current"],
            "local" => ["other"],
            "remote" => [],
            "tag" => [],
            _ => ["current", "other"],
        };
        fixture.Item("renameBranchToolStripMenuItem").Items.OfType<MenuItem>()
            .Select(item => item.Header?.ToString()).Should().Equal(branches);
        string[] tags = tag ? ["release"] : [];
        fixture.Item("deleteTagToolStripMenuItem").Items.OfType<MenuItem>()
            .Select(item => item.Header?.ToString()).Should().Equal(tags);
    }

    [AvaloniaTest]
    [TestCase("rename", false)]
    [TestCase("deleteTag", false)]
    [TestCase("selectInLeftPanel", false)]
    [TestCase("rename", true)]
    [TestCase("deleteTag", true)]
    [TestCase("selectInLeftPanel", true)]
    public void Ref_children_should_execute_the_chosen_safe_action_once_without_bubbling_another_ref(string action, bool bare)
    {
        using GridFixture fixture = new(bare, refs: "mixed");
        fixture.OpenContextMenu();
        string parentName = action switch
        {
            "rename" => "renameBranchToolStripMenuItem",
            "deleteTag" => "deleteTagToolStripMenuItem",
            _ => "tsmiSelectInLeftPanel",
        };
        fixture.AssertMenu(parentName, true);
        string target = action == "deleteTag" ? "release" : "other";
        MenuItem item = fixture.Item(parentName).Items.OfType<MenuItem>()
            .Single(child => child.Header?.ToString() == target);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        if (action == "rename")
        {
            fixture.Commands.Received(1).StartRenameDialog(Arg.Any<WinFormsShims.IWin32Window>(), target);
        }
        else if (action == "deleteTag")
        {
            fixture.Commands.Received(1).StartDeleteTagDialog(Arg.Any<WinFormsShims.IWin32Window>(), target);
        }
        else
        {
            fixture.SelectedRefs.Should().Equal([target],
                "the child callback must not bubble into the parent's first-ref Tag callback");
        }
    }

    [AvaloniaTest]
    [TestCase(1, false)]
    [TestCase(2, false)]
    [TestCase(3, false)]
    [TestCase(1, true)]
    [TestCase(2, true)]
    [TestCase(3, true)]
    public async Task Difftool_menu_should_forward_the_selected_tool_and_source_first_and_latest_revisions(int count, bool custom)
    {
        using GridFixture fixture = new(bare: false, count: count);
        object? previousTools = CachedTools.GetValue(CustomDiffMergeToolCache.DiffToolCache);
        try
        {
            await CustomDiffMergeToolCache.DiffToolCache.ClearAsync();
            fixture.Module.GetEffectiveSetting(Arg.Any<string>(), Arg.Any<string>()).Returns("meld");
            fixture.Module.GetCustomDiffMergeTools(isDiff: true, Arg.Any<CancellationToken>()).Returns(
                "'git difftool --tool=<tool>' may be set to one of the following:\n\t\tkdiff3\n\t\tmeld\n");
            await CustomDiffMergeToolCache.DiffToolCache.GetToolsAsync(fixture.Module, delay: 0, CancellationToken.None);
            AppSettings.ShowAvailableDiffTools.Value = true;
            fixture.Grid.LoadCustomDifftools();
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            fixture.OpenContextMenu();

            MenuItem difftool = fixture.Item("openCommitsWithDiffToolMenuItem");
            difftool.IsEnabled.Should().BeTrue();
            difftool.Items.OfType<MenuItem>().Select(item => item.Tag).Where(tag => tag is not null)
                .Should().Equal("meld", "kdiff3");
            MenuItem clicked = custom
                ? difftool.Items.OfType<MenuItem>().Single(item => item.Tag as string == "kdiff3")
                : difftool;
            clicked.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            string first = count == 1 ? fixture.Revisions[0].FirstParentId.ToString() : fixture.Revisions[0].Guid;
            fixture.Module.Received(1).OpenWithDifftoolDirDiff(first, fixture.Revisions[^1].Guid,
                customTool: custom ? "kdiff3" : null);
            fixture.Module.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IGitModule.OpenWithDifftoolDirDiff))
                .Should().Be(1, "a custom child must not also invoke the parent's default tool");
        }
        finally
        {
            fixture.Grid.CancelLoadCustomDifftools();
            await CustomDiffMergeToolCache.DiffToolCache.ClearAsync();
            CachedTools.SetValue(CustomDiffMergeToolCache.DiffToolCache, previousTools);
        }
    }

    [AvaloniaTest]
    [TestCase("checkout", false)]
    [TestCase("checkout", true)]
    [TestCase("checkout-remote", false)]
    [TestCase("checkout-remote", true)]
    [TestCase("push", false)]
    [TestCase("push", true)]
    [TestCase("merge-commit", false)]
    [TestCase("merge-commit", true)]
    [TestCase("rename", false)]
    [TestCase("rename", true)]
    [TestCase("delete", false)]
    [TestCase("delete", true)]
    [TestCase("delete-remote", false)]
    [TestCase("delete-remote", true)]
    [TestCase("delete-tag", false)]
    [TestCase("delete-tag", true)]
    [TestCase("select-single", false)]
    [TestCase("select-single", true)]
    public void Revision_ref_menu_should_keep_its_offered_actions_with_the_opening_repository(string action, bool switchRepository)
    {
        string refs = action switch
        {
            "merge-commit" => "none",
            "select-single" => "local",
            _ => "mixed",
        };
        using GridFixture fixture = new(bare: false, refs: refs);
        fixture.OpenContextMenu();
        (string parent, string? command, string target) = action switch
        {
            "checkout" => ("checkoutBranchToolStripMenuItem", nameof(IGitUICommands.StartCheckoutBranch), "other"),
            "checkout-remote" => ("checkoutBranchToolStripMenuItem", nameof(IGitUICommands.StartCheckoutRemoteBranch), "origin/other"),
            "push" => ("tsmiPushBranch", nameof(IGitUICommands.StartPushDialog), "other"),
            "merge-commit" => ("mergeBranchToolStripMenuItem", nameof(IGitUICommands.StartMergeBranchDialog), fixture.Revisions[0].Guid),
            "rename" => ("renameBranchToolStripMenuItem", nameof(IGitUICommands.StartRenameDialog), "other"),
            "delete" => ("deleteBranchToolStripMenuItem", nameof(IGitUICommands.StartDeleteBranchDialog), "other"),
            "delete-remote" => ("deleteBranchToolStripMenuItem", nameof(IGitUICommands.StartDeleteRemoteBranchDialog), "origin/other"),
            "delete-tag" => ("deleteTagToolStripMenuItem", nameof(IGitUICommands.StartDeleteTagDialog), "release"),
            _ => ("tsmiSelectInLeftPanel", null, "other"),
        };
        MenuItem menu = fixture.Item(parent);
        MenuItem selected = command is null
            ? menu
            : menu.Items.OfType<MenuItem>().Single(item => item.Header?.ToString() == target);
        if (switchRepository)
        {
            fixture.Commands.Module.Returns(Substitute.For<IGitModule>());
        }

        selected.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        if (command is null)
        {
            fixture.SelectedRefs.Should().Equal(switchRepository ? [] : [target]);
        }
        else
        {
            var calls = fixture.Commands.ReceivedCalls().Where(call => call.GetMethodInfo().Name == command);
            calls.Should().HaveCount(switchRepository ? 0 : 1);
            if (!switchRepository)
            {
                calls.Single().GetArguments().Should().Contain(target);
            }
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Revision_rebase_confirmation_should_use_the_repository_that_offered_the_target(bool interactive, bool switchRepository)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.DontConfirmRebase.Value = false;
        using GridFixture fixture = new(bare: false, refs: "local");
        fixture.OpenContextMenu();
        using UpstreamTaskDialogObserver confirmation = new(window =>
        {
            if (switchRepository)
            {
                fixture.Commands.Module.Returns(Substitute.For<IGitModule>());
            }

            UpstreamTaskDialogObserver.Click(window, "Yes");
        });

        string item = interactive ? "rebaseInteractivelyToolStripMenuItem" : "rebaseToolStripMenuItem";
        fixture.Item(item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        confirmation.Count.Should().Be(1);
        confirmation.Failure.Should().BeNull();
        fixture.Commands.Received(!interactive && !switchRepository ? 1 : 0)
            .StartRebase(Arg.Any<WinFormsShims.IWin32Window?>(), "other");
        fixture.Commands.Received(interactive && !switchRepository ? 1 : 0)
            .StartInteractiveRebase(Arg.Any<WinFormsShims.IWin32Window?>(), "other");
    }

    [AvaloniaTest]
    public void DiffSelectedCommitsWithDifftool_should_keep_the_source_null_base_for_a_root_commit()
    {
        using GridFixture fixture = new(bare: false);
        fixture.Revisions[0].ParentIds = [];
        fixture.Grid.DiffSelectedCommitsWithDifftool("meld");

        fixture.Module.Received(1).OpenWithDifftoolDirDiff(null, fixture.Revisions[0].Guid, customTool: "meld");
    }

    [AvaloniaTest]
    [TestCase("editCommitToolStripMenuItem", "e")]
    [TestCase("rewordCommitToolStripMenuItem", "r")]
    public void Edit_and_reword_should_supply_the_portable_sequence_editor_through_the_real_process_dialog(string item, string action)
    {
        string root = Path.Combine(Path.GetTempPath(), "GitExtensions.SequenceEditor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string config = Path.Combine(root, "global.config");
        File.WriteAllText(config, string.Empty);
        string[] names = ["GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM", "GIT_CONFIG_NOSYSTEM"];
        Dictionary<string, string?> previous = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        Func<bool> previousPlatform = PortableSequenceEditor.TestAccessor.IsMacOS;
        bool previousClose = AppSettings.CloseProcessDialog;
        try
        {
            Environment.SetEnvironmentVariable(names[0], config);
            Environment.SetEnvironmentVariable(names[1], config);
            Environment.SetEnvironmentVariable(names[2], "1");
            PortableSequenceEditor.TestAccessor.IsMacOS = () => true;
            AppSettings.CloseProcessDialog.Value = true;
            using GitModuleTestHelper repository = new(nameof(RevisionGridContextSourceActionTests));
            repository.Module.SetSetting("commit.gpgsign", "false");
            repository.Module.SetSetting("core.editor", "true");
            repository.Module.GitExecutable.RunCommand("commit --allow-empty -qm parent").Should().BeTrue();
            repository.Module.GitExecutable.RunCommand("commit --allow-empty -qm selected").Should().BeTrue();
            using ServiceContainer services = new();
            GitExtensions.ServiceContainerRegistry.RegisterServices(services);
            using GridFixture fixture = new(bare: false, revisions: [repository.Module.GetRevision()], module: repository.Module);
            fixture.Commands.GetService(Arg.Any<Type>()).Returns(call => services.GetService(call.Arg<Type>()));
            string? editor = null;
            bool? succeeded = null;
            using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            {
                if (window is FormProcess process)
                {
                    editor = process.ProcessEnvVariables["GIT_SEQUENCE_EDITOR"];
                    process.Closed += (_, _) => succeeded = !process.ErrorOccurred();
                }
            });

            fixture.OpenContextMenu();
            fixture.Item(item).IsEnabled.Should().BeTrue();
            fixture.Item(item).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            editor.Should().Be(PortableSequenceEditor.GetCommand(action, isMacOS: true));
            editor.Should().NotContain("sed -i -re");
            succeeded.Should().BeTrue();
        }
        finally
        {
            PortableSequenceEditor.TestAccessor.IsMacOS = previousPlatform;
            AppSettings.CloseProcessDialog.Value = previousClose;
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    public void Edit_by_fixup_should_keep_the_original_menu_order_and_ignore_a_root_commit()
    {
        using GridFixture fixture = new(bare: false, kind: "commit");
        fixture.Revisions[0].ParentIds = [];
        fixture.OpenContextMenu();
        fixture.Item("manipulateCommitToolStripMenuItem").Items.OfType<MenuItem>()
            .Take(4).Select(item => item.Name).Should().Equal(
                "editCommitToolStripMenuItem", "editCommitWithFixupToolStripMenuItem",
                "rewordCommitToolStripMenuItem", "fixupCommitToolStripMenuItem");
        int openedWindows = 0;
        using IDisposable subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((_, _) => openedWindows++);

        fixture.Item("editCommitWithFixupToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        openedWindows.Should().Be(0);
    }

    [AvaloniaTest]
    [TestCase("accept")]
    [TestCase("cancel")]
    [TestCase("repository")]
    [TestCase("detach")]
    public void Advanced_filter_should_apply_only_while_its_history_grid_owns_the_dialog(string outcome)
    {
        using GridFixture fixture = new(bare: false);
        fixture.Grid.CurrentFilter.ByMessage = true;
        fixture.Grid.CurrentFilter.Message = "original query";
        int opened = 0;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormRevisionFilter dialog)
            {
                return;
            }

            opened++;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    dialog.FindControl<TextBox>("Message")!.Text.Should().Be("original query");
                    dialog.FindControl<TextBox>("Message")!.Text = "new query";
                    if (outcome == "cancel")
                    {
                        return;
                    }

                    ChangeDialogOwner(fixture, outcome);
                    dialog.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        });

        bool branchFilterEnabled = AppSettings.BranchFilterEnabled;
        try
        {
            fixture.Grid.ShowRevisionFilterDialog();
        }
        finally
        {
            AppSettings.BranchFilterEnabled.Value = branchFilterEnabled;
        }

        opened.Should().Be(1);
        fixture.Grid.CurrentFilter.Message.Should().Be(outcome == "accept" ? "new query" : "original query");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Grid_stash_drop_should_keep_the_repository_that_offered_the_stash(bool switchRepository)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.DontConfirmStashDrop.Value = false;
        using GridFixture fixture = new(bare: false, kind: "stash");
        string selector = fixture.Revisions[0].ReflogSelector!;
        ObjectId objectId = fixture.Revisions[0].ObjectId;
        fixture.Module.RevParse(selector).Returns(objectId);
        IGitModule otherModule = Substitute.For<IGitModule>();
        otherModule.RevParse(selector).Returns(objectId);
        using UpstreamTaskDialogObserver confirmation = new(window =>
        {
            if (switchRepository)
            {
                fixture.Commands.Module.Returns(otherModule);
            }

            UpstreamTaskDialogObserver.Click(window, "Yes");
        });

        fixture.OpenContextMenu();
        fixture.Item("dropStashToolStripMenuItem").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        confirmation.Count.Should().Be(1);
        confirmation.Failure.Should().BeNull();
        fixture.Commands.Received(switchRepository ? 0 : 1).StashDrop(Arg.Any<WinFormsShims.IWin32Window?>(), selector);
    }

    [AvaloniaTest]
    [TestCase(true, "accept")]
    [TestCase(true, "repository")]
    [TestCase(false, "accept")]
    [TestCase(false, "detach")]
    public void Quick_ref_actions_should_use_only_the_grid_that_offered_the_refs(bool rename, string outcome)
    {
        using GridFixture fixture = new(bare: false, refs: "topics");
        int opened = 0;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is not FormQuickGitRefSelector dialog)
            {
                return;
            }

            opened++;
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    ListBox refs = dialog.FindControl<ListBox>("lbxRefs")!;
                    refs.SelectedItem = refs.Items.OfType<ListBoxItem>().Single(item => item.Tag is IGitRef gitRef && gitRef.Name == "topic-two");
                    ChangeDialogOwner(fixture, outcome);
                    dialog.FindControl<Button>("btnAction")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }
            });
        });

        RevisionGridControl.Command command = rename ? RevisionGridControl.Command.RenameRef : RevisionGridControl.Command.DeleteRef;
        fixture.Grid.ExecuteCommand(command).Should().BeTrue();

        opened.Should().Be(1);
        fixture.Commands.Received(rename && outcome == "accept" ? 1 : 0)
            .StartRenameDialog(Arg.Any<WinFormsShims.IWin32Window?>(), "topic-two");
        fixture.Commands.Received(!rename && outcome == "accept" ? 1 : 0)
            .StartDeleteBranchDialog(Arg.Any<WinFormsShims.IWin32Window?>(), "topic-two");
    }

    [AvaloniaTest]
    [TestCase("accept")]
    [TestCase("repository")]
    [TestCase("detach")]
    public void Dropped_patches_should_stop_when_the_first_dialog_loses_its_grid(string outcome)
    {
        using GridFixture fixture = new(bare: false);
        string first = Path.Combine(Path.GetTempPath(), "first fix.patch");
        string second = Path.Combine(Path.GetTempPath(), "second fix.PATCH");
        using DataTransfer data = new();
        foreach (string path in new[] { first, second })
        {
            IStorageFile file = Substitute.For<IStorageFile>();
            file.Path.Returns(new Uri(path));
            data.Add(DataTransferItem.CreateFile(file));
        }

        fixture.Commands.StartApplyPatchDialog(Arg.Any<WinFormsShims.IWin32Window?>(), first).Returns(_ =>
        {
            ChangeDialogOwner(fixture, outcome);
            return true;
        });

        ListBox revisions = fixture.Grid._gridView;
        revisions.RaiseEvent(new DragEventArgs(DragDrop.DropEvent, data, revisions, new Point(10, 10), KeyModifiers.None));

        fixture.Commands.Received(1).StartApplyPatchDialog(Arg.Any<WinFormsShims.IWin32Window?>(), first);
        fixture.Commands.Received(outcome == "accept" ? 1 : 0)
            .StartApplyPatchDialog(Arg.Any<WinFormsShims.IWin32Window?>(), second);
    }

    [AvaloniaTest]
    public void Desktop_route_should_select_the_merge_base_and_open_revision_links()
    {
        using GitModuleTestHelper repository = new(nameof(RevisionGridContextSourceActionTests));
        repository.Module.SetSetting("commit.gpgsign", "false");
        repository.Module.GitExecutable.RunCommand("commit --allow-empty -qm parent").Should().BeTrue();
        GitRevision parent = repository.Module.GetRevision();
        repository.Module.GitExecutable.RunCommand("commit --allow-empty -qm selected").Should().BeTrue();
        GitRevision tip = repository.Module.GetRevision();
        parent.BuildStatus = new GitExtensions.Extensibility.BuildServerIntegration.BuildInfo
        {
            Url = "https://example.invalid/build/1",
            PullRequestUrl = "https://example.invalid/review/2",
        };

        using GridFixture fixture = new(bare: false, revisions: [tip, parent], module: repository.Module);
        fixture.Grid.SetSelectedRevision(tip.ObjectId).Should().BeTrue();
        fixture.Grid.SetSelectedRevision(parent.ObjectId, toggleSelection: true).Should().BeTrue();
        Invoke("GoToMergeBase");
        fixture.Grid.GetSelectedRevisions().Should().Equal(parent);
        using DesktopRouteTests.RecordingShell shell = new();
        Invoke("openBuildReportToolStripMenuItem_Click", fixture.Grid, EventArgs.Empty);
        Invoke("openPullRequestPageStripMenuItem_Click", fixture.Grid, EventArgs.Empty);
        Invoke("getHelpOnHowToUseTheseFeaturesToolStripMenuItem_Click", fixture.Grid, EventArgs.Empty);
        shell.Targets.Should().HaveCount(3);
        shell.Targets[0].Should().Be(parent.BuildStatus.Url);
        shell.Targets[1].Should().Be(parent.BuildStatus.PullRequestUrl);
        shell.Targets[2].Should().Contain("using-autosquash-rebase-feature");

        void Invoke(string method, params object[] arguments)
            => typeof(RevisionGridControl).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(fixture.Grid, arguments);
    }

    private static void ChangeDialogOwner(GridFixture fixture, string outcome)
    {
        if (outcome == "repository")
        {
            fixture.Commands.Module.Returns(Substitute.For<IGitModule>());
        }
        else if (outcome == "detach")
        {
            fixture.Window.Content = null;
        }
    }

    private sealed class GridFixture : IDisposable
    {
        private readonly Dictionary<string, string?> _settings;

        public GridFixture(bool bare, string kind = "commit", string refs = "none", int count = 1, GitRevision[]? revisions = null, IGitModule? module = null)
        {
            string[] keys =
            [
                "difftools.showavailable",
                "showrevisiongridauthoravatarcolumn",
                "showRemoteBranches",
                "showtags",
                "AlwaysShowAdvOpt",
            ];
            _settings = keys.ToDictionary(key => key, key => AppSettings.SettingsContainer.GetValue(key), StringComparer.Ordinal);
            AppSettings.ShowAvailableDiffTools.Value = false;
            AppSettings.ShowAuthorAvatarColumn.Value = false;
            AppSettings.ShowRemoteBranches.Value = true;
            AppSettings.ShowTags.Value = true;
            AppSettings.AlwaysShowAdvOpt.Value = false;
            Module = module ?? Substitute.For<IGitModule>();
            if (module is null)
            {
                Module.GitVersion.Returns(Substitute.For<IGitVersion>());
                Module.IsBareRepository().Returns(bare);
                Module.GetSelectedBranch().Returns("current");
            }

            Commands = Substitute.For<IGitUICommands>();
            Commands.Module.Returns(Module);
            Commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
            Commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
            IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
            source.UICommands.Returns(Commands);
            Grid = new RevisionGridControl(Substitute.For<ICommitDataManager>()) { UICommandsSource = source };
            Grid.SuspendRefreshRevisions();
            Grid.SelectInLeftPanel += SelectedRefs.Add;
            Revisions = revisions ?? [.. Enumerable.Range(1, count).Select(index => new GitRevision(ObjectId.Parse(index.ToString("x40")))
            {
                Subject = "Commit " + index,
                Body = "Commit " + index,
                ParentIds = [ObjectId.Parse((index + 100).ToString("x40"))],
                Author = "Context Test",
            })];
            if (kind == "stash")
            {
                Revisions[0].ReflogSelector = "refs/stash@{3}";
            }
            else if (kind == "autostash")
            {
                Revisions[0].IsAutostash = true;
            }

            if (revisions is null)
            {
                Revisions[0].Refs = refs switch
                {
                    "current" => [Ref("refs/heads/current")],
                    "local" => [Ref("refs/heads/other")],
                    "topics" => [Ref("refs/heads/topic-one"), Ref("refs/heads/topic-two")],
                    "remote" => [Ref("refs/remotes/origin/other")],
                    "tag" => [Ref("refs/tags/release")],
                    "mixed" => [Ref("refs/heads/current"), Ref("refs/heads/other"), Ref("refs/remotes/origin/other"), Ref("refs/tags/release")],
                    _ => [],
                };
            }

            Grid.GetNativeTestAccessor().SetRevisions(Revisions);
            Window = new Window { Width = 1000, Height = 220, Content = Grid };
            Window.Show();
            Window.Activate();
            for (int index = 0; index < Revisions.Length; index++)
            {
                Grid.SetSelectedRevision(Revisions[index].ObjectId, toggleSelection: index > 0).Should().BeTrue();
            }

            Settle();
            Menu = Grid.FindControl<ContextMenu>("mainContextMenu")
                ?? throw new AssertionException("The source context menu must exist.");
        }

        public IGitModule Module { get; }

        public IGitUICommands Commands { get; }

        public RevisionGridControl Grid { get; }

        public GitRevision[] Revisions { get; }

        public Window Window { get; }

        public ContextMenu Menu { get; }

        public List<string> SelectedRefs { get; } = [];

        public MenuItem Item(string name)
            => Grid.FindControl<MenuItem>(name) ?? throw new AssertionException("The source menu item must exist: " + name);

        public void AssertMenu(string name, bool enabled)
        {
            Item(name).IsVisible.Should().Be(enabled, name + " must follow the source context gate");
            Item(name).IsEnabled.Should().Be(enabled, name + " must follow the source context gate");
        }

        public void OpenContextMenu()
        {
            Settle();
            Control row = Grid._gridView.ContainerFromIndex(Revisions.Length - 1) as Control
                ?? throw new AssertionException("The real selected row must be realized.");
            Point point = row.TranslatePoint(new Point(row.Bounds.Width - 5, row.Bounds.Height / 2), Window)
                ?? throw new AssertionException("The real selected row must remain attached.");
            (Window.InputHitTest(point) as Visual)?.GetSelfAndVisualAncestors().Should().Contain(row);
            Window.MouseDown(point, MouseButton.Right);
            Window.MouseUp(point, MouseButton.Right);
            Settle();
            Menu.IsOpen.Should().BeTrue("the actual right-button route must open the row's context menu");
        }

        public void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            using WriteableBitmap frame = Window.CaptureRenderedFrame()
                ?? throw new AssertionException("The actual context-menu owner must render.");
        }

        private GitRef Ref(string name) => new(Module, Revisions[0].ObjectId, name);

        public void Dispose()
        {
            Menu.Close();
            Grid.CancelBackgroundTasks();
            Grid.GetNativeTestAccessor().SetRevisions([]);
            Window.Close();
            Dispatcher.UIThread.RunJobs();
            foreach (KeyValuePair<string, string?> setting in _settings)
            {
                AppSettings.SettingsContainer.SetValue(setting.Key, setting.Value);
            }
        }
    }
}
