using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Extensions;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.Compat;
using GitUI.Properties;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUI.UserControls.RevisionGrid.Graph;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using IHotkeySettingsLoader = ResourceManager.IHotkeySettingsLoader;

namespace GitExtensionsTests;

[TestFixture]
public sealed class RevisionGridSupportTests
{
    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [TestCase(1d, 26d)]
    [TestCase(1.25d, 25.6d)]
    [TestCase(1.5d, 26.666666666666668d)]
    [TestCase(2d, 26d)]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Revision_grid_row_height_should_preserve_original_GDI_pixel_rounding(
        double renderScale,
        double expectedHeightDip)
    {
        // Actual native Segoe UI 9pt Graphics.MeasureString("By") height.
        double actual = RevisionGridControl.CalculateRowHeight(
            measuredTextHeightDip: 17.4609375,
            renderScale);

        actual.Should().BeApproximately(expectedHeightDip, 0.0001);
    }

    [AvaloniaTest]
    public void Empty_repository_control_should_preserve_actions_and_bare_repository_state()
    {
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        source.UICommands.Returns(commands);
        EmptyRepoControl control = new() { UICommandsSource = source };

        Button editGitIgnore = control.FindControl<Button>("btnEditGitIgnore")!;
        Button openCommit = control.FindControl<Button>("btnOpenCommitForm")!;
        editGitIgnore.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        openCommit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        commands.Received(1).StartEditGitIgnoreDialog(control, localExcludes: false);
        commands.Received(1).StartCommitDialog(control);
        control.FindControl<Label>("lblEmptyRepository")!.Content.Should()
            .Be("This repository does not yet contain any commits.");
        KeyboardNavigation.GetTabIndex(editGitIgnore).Should().Be(0);
        KeyboardNavigation.GetTabIndex(openCommit).Should().Be(1);

        EmptyRepoControl bareControl = new(isBareRepository: true);
        bareControl.FindControl<Button>("btnEditGitIgnore")!.IsVisible.Should().BeFalse();
        bareControl.FindControl<Button>("btnOpenCommitForm")!.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Error_and_loading_controls_should_preserve_their_owned_visual_state()
    {
        ErrorControl error = new();

        error.Content.Should().BeOfType<Image>().Which.Source.Should().BeSameAs(Images.StatusBadgeError);

        LoadingControl loading = new();
        loading.Content.Should().BeOfType<WaitSpinner>();
        loading.IsAnimating.Should().BeTrue();

        loading.IsAnimating = false;

        loading.IsAnimating.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Loading_control_should_stretch_its_spinner_through_the_source_fill_layout()
    {
        LoadingControl loading = new();
        Window window = new()
        {
            Width = 546,
            Height = 323,
            Content = loading,
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        WaitSpinner spinner = loading.Content.Should().BeOfType<WaitSpinner>().Subject;
        spinner.Bounds.Size.Should().Be(loading.Bounds.Size);
        spinner.Bounds.Width.Should().BeGreaterThan(32);
        spinner.Bounds.Height.Should().BeGreaterThan(32);
        window.Close();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Loading_mask_should_stop_its_spinner_after_removal_or_owner_close(bool closeOwner)
    {
        Grid host = new();
        host.Mask();
        LoadingControl mask = host.Children.OfType<LoadingControl>().Single();
        WaitSpinner spinner = mask.Content.Should().BeOfType<WaitSpinner>().Subject;
        Window window = new() { Width = 400, Height = 240, Content = host };
        window.Show();
        try
        {
            int initialProgress = spinner.ProgressForTest;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));
            while (spinner.ProgressForTest == initialProgress)
            {
                await Task.Delay(10, timeout.Token);
            }

            if (closeOwner)
            {
                window.Close();
            }
            else
            {
                host.UnMask();
                host.Children.Should().NotContain(mask);
            }

            Dispatcher.UIThread.RunJobs();
            int stoppedProgress = spinner.ProgressForTest;
            await Task.Delay(100);
            spinner.ProgressForTest.Should().Be(stoppedProgress);
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    [Test]
    public void Navigation_history_should_walk_backward_forward_and_clear_forward_on_push()
    {
        ObjectId first = Id('1');
        ObjectId second = Id('2');
        ObjectId third = Id('3');
        NavigationHistory history = new();

        history.Push(first);
        history.Push(second);
        history.Push(third);

        history.NavigateBackward().Should().Be(second);
        history.NavigateBackward().Should().Be(first);
        history.NavigateForward().Should().Be(second);

        history.Push(third);

        history.CanNavigateForward.Should().BeFalse();
        history.NavigateBackward().Should().Be(second);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void DescribeRevision_should_use_the_complete_name_for_ambiguous_refs()
    {
        ObjectId objectId = Id('1');
        IGitRef branch = new GitRef(null!, objectId, "refs/heads/main");
        IGitRef tag = new GitRef(null!, objectId, "refs/tags/main");
        GitRevision revision = new(objectId)
        {
            Refs = [branch],
            Subject = "ambiguous ref",
        };
        IGitUICommandsSource source = CreateUICommandsSource();
        IGitModule module = source.UICommands.Module;
        module.GetCurrentCheckout().Returns(objectId);
        RevisionGridControl control = new() { UICommandsSource = source };

        try
        {
            control.ReloadRevisions(
                module,
                revisionFilter: "HEAD",
                getRefs: _ => [branch, tag]);

            control.DescribeRevision(revision).Should().Be("refs/heads/main");
        }
        finally
        {
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void ReloadRevisions_should_supersede_an_active_load_and_preserve_explicit_selection()
    {
        IGitUICommandsSource source = CreateUICommandsSource();
        RevisionGridControl control = new() { UICommandsSource = source };
        GitRevision previousSelection = Revision('1', "previous selection");
        control.GetNativeTestAccessor().SetRevisions([previousSelection]);
        control._gridView.SelectedItem = previousSelection;
        int loadingCount = 0;
        control.RevisionsLoading += (_, _) => loadingCount++;
        ObjectId requestedSelection = Id('2');

        try
        {
            control.ReloadRevisions(source.UICommands.Module, revisionFilter: "HEAD", getRefs: _ => []);
            control.ReloadRevisions(
                source.UICommands.Module,
                revisionFilter: "HEAD~1",
                selectedObjectId: requestedSelection,
                getRefs: _ => []);

            control.GetNativeTestAccessor().JoinBackgroundOperations();
            loadingCount.Should().Be(2);
            control.GetNativeTestAccessor().PendingSelectedObjectId.Should().Be(requestedSelection);
        }
        finally
        {
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task GetActualRevision_should_restore_the_parent_hidden_by_history_simplification(bool simplify, bool explicitPath)
    {
        const string FileName = "tip.txt";
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        ObjectId parent = ObjectId.Parse(repository.CreateCommit("Undecorated parent"));
        ObjectId tip = ObjectId.Parse(repository.CreateCommit("Branch tip", "content", FileName));
        IGitUICommandsSource source = CreateUICommandsSource();
        source.UICommands.Module.Returns(repository.Module);
        RevisionGridControl control = new() { UICommandsSource = source, ShowUncommittedChangesIfPossible = false };
        control.CurrentFilter.ShowSimplifyByDecoration = simplify;
        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        control.RevisionsLoaded += (_, _) => loaded.TrySetResult();
        try
        {
            if (explicitPath)
            {
                control.ReloadRevisions(repository.Module, revisionFilter: "--parents HEAD", pathFilter: FileName);
            }
            else
            {
                control.PerformRefreshRevisions(repository.Module.GetRefs);
            }

            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));

            GitRevision displayed = control.GetRevision(tip) ?? throw new AssertionException("Missing branch tip.");
            GitRevision actual = control.GetActualRevision(displayed);
            actual.ParentIds.Should().Equal(parent);
            if (simplify || explicitPath)
            {
                actual.Should().NotBeSameAs(displayed);
                displayed.ParentIds.Should().NotContain(parent);
                control.GetRevision(parent).Should().BeNull();
            }
            else
            {
                actual.Should().BeSameAs(displayed);
                control.GetRevision(parent).Should().NotBeNull();
            }

            GitRevision artificial = new(ObjectId.IndexId) { ParentIds = [tip] };
            control.GetActualRevision(artificial).Should().BeSameAs(artificial);

            if (simplify)
            {
                control.SetSelectedRevision(tip).Should().BeTrue();
                control.ExecuteCommand(RevisionGridControl.Command.GoToFirstParent).Should().BeTrue();
                control.SelectedRevision.Should().BeSameAs(control.GetRevision(displayed.FirstParentId));
            }
        }
        finally
        {
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    public async Task Refresh_should_ignore_a_superseded_repository_readers_late_error()
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository previous = new();
        using ReferenceRepository next = new();
        previous.CreateCommit("Previous repository");
        next.CreateCommit("Replacement repository");
        ObjectId previousCommit = previous.Module.GetCurrentCheckout();
        ObjectId nextCommit = next.Module.GetCurrentCheckout();
        IGitUICommandsSource source = CreateUICommandsSource();
        source.UICommands.Module.Returns(previous.Module);
        RevisionGridControl control = new() { UICommandsSource = source };
        TaskCompletionSource oldReaderStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim releaseOldReader = new();
        TaskCompletionSource<IGitModule> revisionsLoaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        control.RevisionsLoaded += (_, e) => revisionsLoaded.TrySetResult(e.GitModule);
        try
        {
            control.PerformRefreshRevisions(_ =>
            {
                oldReaderStarted.TrySetResult();
                if (!releaseOldReader.Wait(TimeSpan.FromSeconds(20)))
                {
                    throw new TimeoutException("The superseded reader was not released.");
                }

                throw new InvalidOperationException("Late failure from the previous repository.");
            });
            await oldReaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            control.GetTestAccessor().IsDataLoadComplete.Should().BeFalse();

            IGitUICommands replacementCommands = CreateUICommandsSource().UICommands;
            replacementCommands.Module.Returns(next.Module);
            source.UICommands.Returns(replacementCommands);
            control.OnRepositoryChanged();
            control.PerformRefreshRevisions(next.Module.GetRefs);
            IGitModule publishedModule = await revisionsLoaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
            publishedModule.Should().BeSameAs(next.Module);

            releaseOldReader.Set();
            control.GetNativeTestAccessor().JoinBackgroundOperations();
            Dispatcher.UIThread.RunJobs();

            control.GetTestAccessor().IsDataLoadComplete.Should().BeTrue();
            control.GetRevision(nextCommit).Should().NotBeNull();
            control.GetRevision(previousCommit).Should().BeNull();
            control.revisionPage.Content.Should().BeSameAs(control._gridView);
        }
        finally
        {
            releaseOldReader.Set();
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    public void Refresh_should_cancel_the_reader_when_a_loading_callback_throws()
    {
        using AppSettingsTestScope settings = new();
        using ReferenceRepository repository = new();
        repository.CreateCommit("Cancelled load");
        IGitUICommandsSource source = CreateUICommandsSource();
        source.UICommands.Module.Returns(repository.Module);
        RevisionGridControl control = new() { UICommandsSource = source };
        control.RevisionsLoading += (_, _) => throw new InvalidOperationException("Callback failed");
        try
        {
            Action refresh = () => control.PerformRefreshRevisions(repository.Module.GetRefs);
            refresh.Should().Throw<InvalidOperationException>().WithMessage("Callback failed");
            control.GetNativeTestAccessor().JoinBackgroundOperations();
            Dispatcher.UIThread.RunJobs();

            control.GetTestAccessor().IsDataLoadComplete.Should().BeTrue();
            control.GetRevision(repository.Module.GetCurrentCheckout()).Should().BeNull();
            control.revisionPage.Content.Should().BeOfType<ErrorControl>();
        }
        finally
        {
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    public void Refresh_should_not_reenter_during_synchronous_loading_callbacks()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        int loadingCount = 0;
        control.RevisionsLoading += (_, _) =>
        {
            loadingCount++;
            if (loadingCount == 1)
            {
                control.PerformRefreshRevisions(_ => []);
            }
        };

        try
        {
            control.PerformRefreshRevisions(_ => []);
            loadingCount.Should().Be(1);
        }
        finally
        {
            control.CancelBackgroundTasks();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Revision_grid_should_show_its_source_loading_page_when_first_attached()
    {
        RevisionGridControl control = new();
        Window window = new() { Width = 500, Height = 240, Content = control };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            control.revisionPage.Content.Should().BeSameAs(control._gridView);
            control.GetVisualDescendants().OfType<LoadingControl>().Should().ContainSingle();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Revision_grid_should_preserve_rows_populated_before_first_attachment()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        control.GetNativeTestAccessor().SetRevisions([Revision('1', "already loaded")]);
        Window window = new() { Width = 500, Height = 240, Content = control };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            control.revisionPage.Content.Should().BeSameAs(control._gridView);
            control._gridView.ItemCount.Should().Be(1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Selection_changed_should_throttle_rapid_revision_navigation_like_the_original()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        Window window = new() { Width = 500, Height = 240, Content = control };
        window.Show();
        try
        {
            control.GetNativeTestAccessor().SetRevisions(
            [
                Revision('1', "first"),
                Revision('2', "second"),
                Revision('3', "third"),
            ]);
            Dispatcher.UIThread.RunJobs();

            int selectionChangedCount = 0;
            control.SelectionChanged += (_, _) => selectionChangedCount++;
            ListBox revisions = control._gridView;

            revisions.SelectedIndex = 0;
            revisions.SelectedIndex = 1;
            revisions.SelectedIndex = 2;

            selectionChangedCount.Should().Be(0);
            Thread.Sleep(100);
            Dispatcher.UIThread.RunJobs();
            selectionChangedCount.Should().Be(1);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Parent_child_navigation_history_should_reverse_the_last_direction()
    {
        ObjectId child = Id('1');
        ObjectId parent = Id('2');
        ObjectId selected = default;
        ParentChildNavigationHistory? history = null;
        history = new ParentChildNavigationHistory(objectId =>
        {
            selected = objectId;
            history!.RevisionsSelectionChanged();
        });

        history.NavigateToParent(child, parent);

        selected.Should().Be(parent);
        history.HasPreviousChild.Should().BeTrue();

        history.NavigateToPreviousChild(parent);

        selected.Should().Be(child);
        history.HasPreviousParent.Should().BeTrue();
    }

    [Test]
    public void Add_should_raise_shared_ancestors_when_a_child_arrives_after_a_merge()
    {
        ObjectId tip = Id('1');
        ObjectId merge = Id('2');
        ObjectId left = Id('3');
        ObjectId right = Id('4');
        ObjectId fork = Id('5');
        ObjectId root = Id('6');
        RevisionGraph graph = new() { HeadId = tip };
        graph.Add(new GitRevision(merge) { ParentIds = [left, right] });
        graph.Add(new GitRevision(left) { ParentIds = [root] });
        graph.Add(new GitRevision(right) { ParentIds = [fork] });
        graph.Add(new GitRevision(fork) { ParentIds = [root] });
        graph.Add(new GitRevision(root) { ParentIds = [] });
        Node(0).Objectid.Should().Be(merge);

        // The shared root must stay above the longer arm even though the shorter arm reached it first.
        graph.Add(new GitRevision(tip) { ParentIds = [merge] });
        graph.LoadingCompleted();

        graph.GetTestAccessor().ValidateTopoOrder().Should().BeTrue();
        Node(0).Objectid.Should().Be(tip);
        Node(1).Objectid.Should().Be(merge);
        RevisionGraphRevision ancestor = Node(5);
        ancestor.Objectid.Should().Be(root);
        ancestor.Children.Select(child => child.Objectid).Should().BeEquivalentTo([left, fork]);
        Enumerable.Range(0, graph.Count).Should().OnlyContain(index => graph.IsRowRelative(index));

        graph.HighlightBranch(right);
        Enumerable.Range(0, graph.Count).Where(graph.IsRowRelative)
            .Select(index => Node(index).Objectid).Should().BeEquivalentTo([right, fork, root]);

        return;

        RevisionGraphRevision Node(int row) => graph.GetNodeForRow(row) ?? throw new AssertionException($"Missing row {row}.");
    }

    [Test]
    public void Visible_row_range_should_enumerate_and_compare_like_the_original()
    {
        VisibleRowRange range = new(fromIndex: 3, count: 4);

        range.Should().Equal(3, 4, 5, 6);
        range.Contains(2).Should().BeFalse();
        range.Contains(3).Should().BeTrue();
        range.Contains(6).Should().BeTrue();
        range.Contains(7).Should().BeFalse();
        range.Equals(new VisibleRowRange(3, 4)).Should().BeTrue();
        range.ToString().Should().Be("[3, 6] 4 rows");
    }

    [AvaloniaTest]
    [Category("P8.6h.1")]
    public void SetSelectedRevision_should_focus_the_grid_and_replace_an_existing_selection()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        RevisionGridTestSupport.Accessor accessor = control.GetNativeTestAccessor();
        GitRevision[] revisions = [Revision(1), Revision(2), Revision(3)];
        accessor.SetRevisions(revisions);
        TextBox otherControl = new();
        Grid host = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { control, otherControl },
        };
        Grid.SetRow(otherControl, 1);
        Window window = new() { Width = 900, Height = 160, Content = host };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            control.MultiSelect = true;
            accessor.Revisions.SelectedItems!.Add(revisions[0]);
            accessor.Revisions.SelectedItems!.Add(revisions[1]);
            otherControl.Focus(NavigationMethod.Pointer).Should().BeTrue();

            control.SetSelectedRevision(revisions[2].ObjectId).Should().BeTrue();
            Dispatcher.UIThread.RunJobs();

            accessor.Revisions.SelectedItems!.Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(revisions[2]);
            accessor.Revisions.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6h.3a")]
    public void Quick_search_should_preserve_text_key_clipboard_wrap_error_and_timeout_routes()
    {
        int originalTimeout = AppSettings.RevisionGridQuickSearchTimeout;
        GitExtensions.Shims.WinForms.IClipboard? originalClipboard = TryGetClipboard();
        try
        {
            AppSettings.RevisionGridQuickSearchTimeout.Value = 1;
            GitExtensions.Shims.WinForms.ShimHost.Clipboard = new RecordingClipboard { Text = "target" };
            ListBox revisions = new()
            {
                ItemsSource = new[]
                {
                    Revision('1', "first"),
                    Revision('2', "target one"),
                    Revision('3', "target two"),
                },
                SelectedIndex = 0,
            };
            SolidColorBrush successBrush = new(Colors.Green);
            SolidColorBrush errorBrush = new(Colors.Red);
            revisions.Resources.Add("GitExtensionsToolTipForegroundBrush", successBrush);
            revisions.Resources.Add("GitExtensionsErrorForegroundBrush", errorBrush);
            Grid overlay = new();
            overlay.Children.Add(revisions);
            QuickSearchProvider provider = new(revisions, overlay, () => string.Empty);
            Window window = new() { Width = 500, Height = 200, Content = overlay };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                TextInputEventArgs input = new()
                {
                    RoutedEvent = InputElement.TextInputEvent,
                    Text = "target",
                };

                provider.OnKeyPress(input);

                input.Handled.Should().BeTrue();
                revisions.SelectedIndex.Should().Be(1);
                Border status = overlay.Children.OfType<Border>().Single();
                status.IsVisible.Should().BeTrue();
                TextBlock statusText = (TextBlock)status.Child!;
                statusText.Text.Should().EndWith("target");
                statusText.Foreground.Should().BeSameAs(successBrush);

                provider.NextResult(down: true);
                revisions.SelectedIndex.Should().Be(2);
                provider.NextResult(down: false);
                revisions.SelectedIndex.Should().Be(1);
                provider.NextResult(down: true);
                revisions.SelectedIndex.Should().Be(2);

                provider.OnPreviewKeyDown(KeyArgs(Avalonia.Input.Key.Back));
                statusText.Text.Should().EndWith("targe");

                provider.Cancel().Should().BeTrue();
                status.IsVisible.Should().BeFalse();
                provider.Cancel().Should().BeFalse("Esc reaches the hotkeys when the quick search is inactive");

                provider.OnPreviewKeyDown(KeyArgs(Avalonia.Input.Key.V, KeyModifiers.Control));
                statusText.Text.Should().EndWith("target");
                revisions.SelectedIndex.Should().Be(2);

                provider.Cancel();
                input.Text = "missing";
                provider.OnKeyPress(input);

                revisions.SelectedIndex.Should().Be(2);
                statusText.Foreground.Should().BeSameAs(errorBrush);

                Thread.Sleep(20);
                Dispatcher.UIThread.RunJobs();
                status.IsVisible.Should().BeFalse();
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            AppSettings.RevisionGridQuickSearchTimeout.Value = originalTimeout;
            GitExtensions.Shims.WinForms.ShimHost.Clipboard = originalClipboard ?? new RecordingClipboard();
        }

        static KeyEventArgs KeyArgs(Key key, KeyModifiers modifiers = KeyModifiers.None) => new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
        };
    }

    [Test]
    public void Index_watcher_should_detect_changes_below_an_unchanged_refs_directory()
    {
        using GitModuleTestHelper repository = new(nameof(RevisionGridSupportTests));
        string gitDir = repository.Module.WorkingDirGitDir;
        string nested = Directory.CreateDirectory(Path.Join(gitDir, "refs", "heads", "feature")).FullName;
        DateTime since = DateTime.UtcNow.AddMinutes(1);

        IndexWatcher.TestAccessor.HasChangedSince(gitDir, gitDir, since).Should().BeFalse();
        Directory.SetLastWriteTimeUtc(nested, since.AddMinutes(1));
        IndexWatcher.TestAccessor.HasChangedSince(gitDir, gitDir, since).Should().BeTrue();
        Directory.GetLastWriteTimeUtc(Path.Join(gitDir, "refs")).Should().BeBefore(since);
    }

    [Test]
    public void Index_watcher_should_report_changed_when_invalid_repository_paths_disable_watching()
    {
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitModule module = Substitute.For<IGitModule>();
        source.UICommands.Returns(commands);
        commands.Module.Returns(module);
        module.WorkingDirGitDir.Returns(Path.Combine(Path.GetTempPath(), "gitextensions-missing-index-watcher"));
        module.IsValidGitWorkingDir().Returns(false);
        using IndexWatcher watcher = new(source);
        List<bool> changes = [];
        watcher.Changed += (_, e) => changes.Add(e.IsIndexChanged);

        watcher.Reset();
        watcher.GetTestAccessor().RaiseChanged(Path.Join(module.WorkingDirGitDir, "index"));

        changes.Should().Equal(true);
    }

    [AvaloniaTest]
    [Category("P8.6h.3a")]
    public void Menu_caption_and_multiline_indicator_should_use_native_noninteractive_controls()
    {
        GitUI.Compat.WinFormsControls.ToolStripMenuItem caption = new();
        MenuItem owner = new();

        MenuUtil.SetAsCaptionMenuItem(caption, owner);

        caption.IsEnabled.Should().BeFalse();
        caption.Focusable.Should().BeFalse();
        caption.IsHitTestVisible.Should().BeFalse();
        caption.Classes.Should().Contain("gitextensions-menu-caption");

        MultilineIndicator indicator = new();
        indicator.Update(Revision('1', "subject", multiline: true));
        indicator.IsVisible.Should().BeTrue();
        indicator.Width.Should().Be(26);
        indicator.Height.Should().Be(11);

        indicator.Update(Revision('2', "subject", multiline: false));
        indicator.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Revision_grid_context_menu_should_preserve_the_original_item_order()
    {
        RevisionGridControl control = new();
        ContextMenu contextMenu = control.FindControl<ContextMenu>("mainContextMenu")
            ?? throw new InvalidOperationException("The revision context menu was not created.");

        contextMenu.MinWidth.Should().Be(0, "the source sets Size but leaves MinimumSize empty");
        contextMenu.Width.Should().Be(double.NaN, "the menu must measure the full caption and shortcut together");
        contextMenu.Items.OfType<Control>().Select(item => item.Name).Should().Equal(
            "markRevisionAsBadToolStripMenuItem",
            "markRevisionAsGoodToolStripMenuItem",
            "bisectSkipRevisionToolStripMenuItem",
            "stopBisectToolStripMenuItem",
            "sepBisect",
            "copyToClipboardToolStripMenuItem",
            "sepCopy",
            "applyStashToolStripMenuItem",
            "popStashToolStripMenuItem",
            "dropStashToolStripMenuItem",
            "sepStash",
            "checkoutBranchToolStripMenuItem",
            "tsmiPushBranch",
            "mergeBranchToolStripMenuItem",
            "rebaseOnToolStripMenuItem",
            "resetCurrentBranchToHereToolStripMenuItem",
            "sepBranch",
            "resetChangesToolStripMenuItem",
            "commitToolStripMenuItem",
            "createNewBranchToolStripMenuItem",
            "resetAnotherBranchToHereToolStripMenuItem",
            "renameBranchToolStripMenuItem",
            "deleteBranchToolStripMenuItem",
            "sepBranchModification",
            "createTagToolStripMenuItem",
            "deleteTagToolStripMenuItem",
            "sepCommit",
            "checkoutRevisionToolStripMenuItem",
            "revertCommitToolStripMenuItem",
            "cherryPickCommitToolStripMenuItem",
            "archiveRevisionToolStripMenuItem",
            "manipulateCommitToolStripMenuItem",
            "sepCompare",
            "compareToolStripMenuItem",
            "sepNavigate",
            "navigateToolStripMenuItem",
            "tsmiSelectInLeftPanel",
            "viewToolStripMenuItem",
            "runScriptToolStripMenuItem",
            "openBuildReportToolStripMenuItem",
            "openPullRequestPageStripMenuItem",
            "tsmiOtherActions");

        control.FindControl<MenuItem>("rebaseOnToolStripMenuItem")!.Items.OfType<Control>().Select(item => item.Name).Should().Equal(
            "rebaseToolStripMenuItem",
            "rebaseInteractivelyToolStripMenuItem",
            "sepRebase",
            "rebaseWithAdvOptionsToolStripMenuItem");
        control.FindControl<MenuItem>("manipulateCommitToolStripMenuItem")!.Items.OfType<Control>().Select(item => item.Name).Should().Equal(
            "editCommitToolStripMenuItem",
            "editCommitWithFixupToolStripMenuItem",
            "rewordCommitToolStripMenuItem",
            "fixupCommitToolStripMenuItem",
            "squashCommitToolStripMenuItem",
            "amendCommitToolStripMenuItem",
            "getHelpOnHowToUseTheseFeaturesToolStripMenuItem");
        control.FindControl<MenuItem>("compareToolStripMenuItem")!.Items.OfType<Control>().Select(item => item.Name).Should().Equal(
            "openCommitsWithDiffToolMenuItem",
            "sepCompareDropdown",
            "compareToBranchToolStripMenuItem",
            "compareWithCurrentBranchToolStripMenuItem",
            "selectAsBaseToolStripMenuItem",
            "compareToBaseToolStripMenuItem",
            "compareToWorkingDirectoryMenuItem",
            "compareSelectedCommitsMenuItem");
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.5)]
    public void Revision_grid_context_menu_should_resize_with_its_commands_and_shortcuts(double scale)
    {
        RevisionGridControl control = new();
        GitUI.Compat.WinFormsControls.ContextMenuStrip menu = control.FindControl<GitUI.Compat.WinFormsControls.ContextMenuStrip>("mainContextMenu")!;
        MenuItem commit = control.FindControl<MenuItem>("commitToolStripMenuItem")!;
        MenuItem reset = control.FindControl<MenuItem>("resetCurrentBranchToHereToolStripMenuItem")!;
        Window window = new() { Width = 500, Height = 240, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            menu.Items.Clear();
            menu.Items.Add(commit);
            commit.IsVisible = true;
            double compact = OpenAndMeasure();
            compact.Should().BeLessThan(266, "the 100% full menu width is not a minimum for other command sets");

            menu.Items.Add(reset);
            reset.IsVisible = false;
            double expanded = OpenAndMeasure();
            expanded.Should().BeGreaterThan(compact);
            reset.InputGesture = new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift);
            OpenAndMeasure().Should().BeGreaterThan(expanded);
            menu.Items.Remove(reset);
            OpenAndMeasure().Should().BeApproximately(compact, 1);
        }
        finally
        {
            menu.Close();
            window.Close();
        }

        double OpenAndMeasure()
        {
            menu.Open(control._gridView);
            Dispatcher.UIThread.RunJobs();
            WinFormsToolStripMenuSizer.ApplyContextMenu(menu, scale);
            Dispatcher.UIThread.RunJobs();
            TopLevel.GetTopLevel(menu)!.UpdateLayout();
            NativeToolStripDropDownLayout.Group group = new(menu, [.. menu.Items.OfType<Control>()], null, null, scale);
            commit.MinWidth.Should().BeApproximately(group.ItemSize.Width, 0.01);
            double width = menu.Bounds.Width;
            width.Should().BeGreaterThanOrEqualTo(commit.MinWidth);
            menu.Close();
            Dispatcher.UIThread.RunJobs();
            return width;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    public void Revision_grid_menu_commands_should_preserve_the_original_navigate_and_view_inventory()
    {
        RevisionGridControl control = new();

        control.MenuCommands.NavigateMenuCommands.Where(command => !command.IsSeparator).Select(command => command.Name).Should().Equal(
            "ToggleBetweenArtificialAndHeadCommits",
            "GotoCurrentRevision",
            "GotoCommit",
            "GotoChildCommit",
            "GotoParentCommit",
            "GotoFirstParentCommit",
            "GotoLastParentCommit",
            "GotoMergeBaseCommit",
            "NavigateBackward",
            "NavigateForward",
            "QuickSearch",
            "PrevQuickSearch",
            "NextQuickSearch");
        control.MenuCommands.ViewMenuCommands.Where(command => !command.IsSeparator).Select(command => command.Name).Should().Equal(
            "BranchesToolStripMenuItem",
            "ShowAllBranches",
            "ShowCurrentBranchOnly",
            "ShowFilteredBranches",
            "ShowReflogReferences",
            "filterToolStripMenuItem",
            "drawNonrelativesGrayToolStripMenuItem",
            "HighlightSelectedBranch",
            "CommitsToolStripMenuItem",
            "ShowArtificialCommits",
            "ShowStashes",
            "showGitNotesToolStripMenuItem",
            "ShowSessionRefs",
            "Grid_labelsToolStripMenuItem",
            "ShowRemoteBranches",
            "showTagsToolStripMenuItem",
            "ShowSuperprojectTags",
            "ShowSuperprojectRemoteBranches",
            "ShowSuperprojectBranches",
            "Grid_infoToolStripMenuItem",
            "showBuildStatusIconToolStripMenuItem",
            "showBuildStatusTextToolStripMenuItem",
            "showCommitMessageBodyToolStripMenuItem",
            "showAuthorDateToolStripMenuItem",
            "showRelativeDateToolStripMenuItem",
            "ColumnsToolStripMenuItem",
            "showRevisionGraphColumnToolStripMenuItem",
            "showGitNotesColumnToolStripMenuItem",
            "showAuthorAvatarColumnToolStripMenuItem",
            "showAuthorNameColumnToolStripMenuItem",
            "showDateColumnToolStripMenuItem",
            "showIdColumnToolStripMenuItem",
            "SortingToolStripMenuItem",
            "AuthorDateSort",
            "TopoOrder",
            "Settings_persistenceToolStripMenuItem",
            "SaveAsDefault");
        control.MenuCommands.NavigateMenuCommands.Single(command => command.Name == "GotoCommit")
            .ExecuteAction.Should().NotBeNull();
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Checked_menu_commands_should_create_native_checkbox_menu_items()
    {
        bool isChecked = true;
        MenuCommand command = new()
        {
            Name = "checkedToolStripMenuItem",
            Text = "Checked",
            IsCheckedFunc = () => isChecked,
        };

        MenuItem item = MenuCommand.CreateToolStripItem(command).Should().BeOfType<MenuItem>().Subject;
        command.RegisterMenuItem(item);
        command.SetCheckForRegisteredMenuItems();

        item.ToggleType.Should().Be(MenuItemToggleType.CheckBox);
        item.IsChecked.Should().BeTrue();
        item.Classes.Should().Contain("gitextensions-menu-command-toggle");
        Grid checkIcon = item.Icon.Should().BeOfType<Grid>().Subject;
        checkIcon.Width.Should().Be(18);
        checkIcon.Height.Should().Be(18);

        isChecked = false;
        command.SetCheckForRegisteredMenuItems();

        item.IsChecked.Should().BeFalse();
        item.Icon.Should().BeNull("an unchecked ToolStrip menu item leaves the shared image/check gutter empty");
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void View_menu_should_size_from_its_current_content()
    {
        RevisionGridControl control = new();

        control.ViewMenuItem.Items.OfType<MenuItem>().Should().OnlyContain(item => double.IsNaN(item.Width));
        control.ViewMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        double measuredWidth = control.ViewMenuItem.Items.OfType<MenuItem>().Select(item => item.Width).Distinct().Single();

        measuredWidth.Should().BeGreaterThan(0);
        control.ViewMenuItem.Items.OfType<MenuItem>().Should().OnlyContain(item => item.Width == measuredWidth);
        control.ViewMenuItem.Items.OfType<Separator>().Should().OnlyContain(separator => double.IsNaN(separator.Width));
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Copy_context_menu_should_rebuild_the_original_branch_tag_and_revision_groups()
    {
        GitRevision revision = Revision('1', "subject");
        revision.AuthorEmail = "author@example.com";
        revision.Refs =
        [
            new GitRef(null!, revision.ObjectId, "refs/heads/branch1"),
            new GitRef(null!, revision.ObjectId, "refs/tags/tag1"),
        ];
        CopyContextMenuItem item = new();
        item.SetRevisionFunc(() => [revision]);

        item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

        item.Items.Should().HaveCount(10);
        item.Items[0].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripMenuItem>().Which.Header.Should().Be(TranslatedStrings.Branches);
        item.Items[1].Should().BeOfType<MenuItem>().Which.Header.Should().Be("_1:   branch1");
        item.Items[3].Should().BeOfType<GitUI.Compat.WinFormsControls.ToolStripMenuItem>().Which.Header.Should().Be(TranslatedStrings.Tags);
        item.Items[4].Should().BeOfType<MenuItem>().Which.Header.Should().Be("_2:   tag1");
        item.Items[6].Should().BeOfType<MenuItem>().Which.Header!.ToString().Should().StartWith("_Commit hash");
        item.Items.OfType<MenuItem>().Select(menuItem => menuItem.Width).Distinct().Should().ContainSingle();
        item.Items.OfType<MenuItem>().Should().OnlyContain(
            menuItem => menuItem.Padding.Left == 0 && menuItem.Padding.Right == 0);
        item.Items.OfType<Separator>().Should().OnlyContain(separator => separator.Margin == default);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6h.3b.1")]
    public void Copy_context_menu_should_filter_refs_split_dates_and_copy_multi_revision_payloads()
    {
        GitRevision first = Revision('a', "first");
        first.AuthorEmail = "first@example.com";
        first.AuthorUnixTime = 1_700_000_000;
        first.CommitUnixTime = 1_700_000_100;
        first.Refs =
        [
            new GitRef(null!, first.ObjectId, "refs/heads/visible"),
            new GitRef(null!, first.ObjectId, "refs/heads/hidden"),
        ];
        GitRevision second = Revision('b', "second");
        second.AuthorEmail = "second@example.com";
        second.AuthorUnixTime = 1_700_001_000;
        second.CommitUnixTime = 1_700_001_100;
        CopyContextMenuItem item = new();
        item.SetFilterRefsFunc(refs => refs.Where(gitRef => gitRef.Name != "hidden"));
        item.SetRevisionFunc(() => [first, second]);
        RecordingClipboard clipboard = new();
        GitExtensions.Shims.WinForms.IClipboard? originalClipboard = TryGetClipboard();
        GitExtensions.Shims.WinForms.ShimHost.Clipboard = clipboard;
        try
        {
            item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));

            string[] headers = [.. item.Items.OfType<MenuItem>().Select(menuItem => menuItem.Header?.ToString() ?? string.Empty)];
            headers.Should().Contain("_1:   visible");
            headers.Should().NotContain(header => header.Contains("hidden", StringComparison.Ordinal));
            headers.Count(header => header.Contains("date", StringComparison.OrdinalIgnoreCase)).Should().Be(2);
            MenuItem commitIds = item.Items.OfType<MenuItem>()
                .Single(menuItem => menuItem.Header?.ToString()?.Contains("Commit hash", StringComparison.Ordinal) == true);

            commitIds.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            clipboard.Text.Should().Be(first.Guid + "\n" + second.Guid);
        }
        finally
        {
            GitExtensions.Shims.WinForms.ShimHost.Clipboard = originalClipboard ?? new RecordingClipboard();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    public void Revision_grid_tooltip_provider_should_be_installed_with_the_original_setting()
    {
        RevisionGridControl control = new();
        System.Reflection.FieldInfo field = typeof(RevisionGridControl).GetField(
            "_toolTipProvider",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("The revision tooltip provider field was not created.");
        RevisionGridToolTipProvider provider = (RevisionGridToolTipProvider)field.GetValue(control)!;

        provider.ShowRevisionGridTooltips.Should().Be(AppSettings.ShowRevisionGridTooltips.Value);
        provider.SetTruncation(columnIndex: 1, rowIndex: 2, truncated: true);
        provider.Clear();
        provider.Hide().Should().BeFalse();
        provider.GetTestAccessor().PreviousRowIndex.Should().Be(-1);
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Revision_grid_tooltip_reload_should_release_retired_cells_and_allow_reregistration()
    {
        RevisionGridControl control = new();
        RevisionGridToolTipProvider provider = new(control);
        TextBlock cell = new() { Text = "commit subject" };
        GitRevision revision = new(ObjectId.Parse("1111111111111111111111111111111111111111"));
        System.Reflection.FieldInfo statesField = typeof(RevisionGridToolTipProvider).GetField(
            "_cellStates", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        System.Collections.IDictionary states = (System.Collections.IDictionary)statesField.GetValue(provider)!;

        for (int iteration = 0; iteration < 3; iteration++)
        {
            provider.UpdateCell(cell, 1, 0, revision);
            states.Count.Should().Be(1);
            ToolTip.SetTip(cell, "old tooltip");
            provider.Clear();

            states.Count.Should().Be(0);
            ToolTip.GetTip(cell).Should().BeNull();
            provider.Hide().Should().BeFalse();
        }
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public void Revision_grid_tooltip_recycling_should_clear_the_previous_commit_text()
    {
        RevisionGridToolTipProvider provider = new(new RevisionGridControl());
        TextBlock cell = new() { Text = "old subject" };
        provider.UpdateCell(cell, 1, 0, new GitRevision(ObjectId.Parse("1111111111111111111111111111111111111111")));
        ToolTip.SetTip(cell, "old tooltip");

        provider.UpdateCell(cell, 1, 0, new GitRevision(ObjectId.Parse("2222222222222222222222222222222222222222")));

        ToolTip.GetTip(cell).Should().BeNull();
        ToolTip.GetIsOpen(cell).Should().BeFalse();
    }

    [AvaloniaTest]
    public void Revision_grid_tooltip_hide_should_report_whether_the_tooltip_was_shown()
    {
        RevisionGridToolTipProvider provider = new(new RevisionGridControl());
        TextBlock cell = new() { Text = "commit subject" };
        Window window = new() { Content = cell, Width = 280, Height = 110 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            provider.UpdateCell(cell, 1, 0, new GitRevision(ObjectId.Parse("1111111111111111111111111111111111111111")));
            ToolTip.SetTip(cell, "Commit subject with detail");
            RevisionGridToolTipProvider.TestAccessor accessor = provider.GetTestAccessor();

            for (int cycle = 0; cycle < 3; cycle++)
            {
                ToolTip.SetIsOpen(cell, true);
                accessor.IsShown.Should().BeTrue();
                provider.Hide().Should().BeTrue("Esc closes a shown tooltip");
                ToolTip.GetIsOpen(cell).Should().BeFalse();
                accessor.IsShown.Should().BeFalse();
                provider.Hide().Should().BeFalse("Esc reaches the hotkeys when no tooltip is shown");

                // A tooltip which closed on its own, e.g. on pointer leave, does not consume Esc
                ToolTip.SetIsOpen(cell, true);
                ToolTip.SetIsOpen(cell, false);
                accessor.IsShown.Should().BeFalse();
                provider.Hide().Should().BeFalse();
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Revision_grid_tooltip_should_close_after_the_source_auto_pop_delay()
    {
        RevisionGridToolTipProvider provider = new(new RevisionGridControl());
        TextBlock cell = new() { Text = "commit subject" };
        Window window = new() { Content = cell, Width = 280, Height = 110 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            provider.UpdateCell(cell, 1, 0, new GitRevision(ObjectId.Parse("1111111111111111111111111111111111111111")));
            ToolTip.SetTip(cell, "Commit subject with detail");
            ToolTip.SetIsOpen(cell, true);
            ToolTip.GetIsOpen(cell).Should().BeTrue();
            RevisionGridToolTipProvider.TestAccessor accessor = provider.GetTestAccessor();
            accessor.ToolTip.Should().BeSameAs(cell);
            accessor.GetToolTipText().Should().Be("Commit subject with detail");
            System.Reflection.FieldInfo timerField = typeof(RevisionGridToolTipProvider)
                .GetField("_autoPopTimer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            DispatcherTimer timer = (DispatcherTimer)timerField.GetValue(provider)!;
            timer.Interval.Should().Be(TimeSpan.FromMilliseconds(short.MaxValue));
            timer.IsEnabled.Should().BeTrue();

            ToolTip.SetIsOpen(cell, false);
            timer.IsEnabled.Should().BeFalse();
            ToolTip.SetIsOpen(cell, true);
            timer.IsEnabled.Should().BeTrue();

            await Task.Delay(TimeSpan.FromMilliseconds(short.MaxValue) + TimeSpan.FromSeconds(1));
            Dispatcher.UIThread.RunJobs();

            timer.IsEnabled.Should().BeFalse();
            ToolTip.GetIsOpen(cell).Should().BeFalse();
        }
        finally
        {
            provider.Clear();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    public void Revision_grid_message_tooltip_should_include_body_notes_and_refs_like_the_original()
    {
        bool originalTooltips = AppSettings.ShowRevisionGridTooltips.Value;
        bool originalNotesColumn = AppSettings.ShowGitNotesColumn.Value;
        try
        {
            AppSettings.ShowRevisionGridTooltips.Value = true;
            AppSettings.ShowGitNotesColumn.Value = false;
            RevisionGridControl control = new();
            MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
                .Single(column => column.Name == "Message");
            GitRevision revision = Revision('a', "subject", multiline: true);
            revision.Body = "subject\n\nbody detail";
            revision.Notes = "review note";
            revision.Refs = [new GitRef(null!, revision.ObjectId, "refs/heads/branch1")];

            provider.TryGetToolTip(x: null, revision, highlightRef: null, out string? toolTip).Should().BeTrue();

            toolTip.Should().Contain("body detail");
            toolTip.Should().Contain("Notes:");
            toolTip.Should().Contain("review note");
            toolTip.Should().Contain("[branch1]");

            provider.TryGetToolTip(x: null, revision, revision.Refs[0], out string? refToolTip).Should().BeTrue();
            refToolTip.Should().Contain("[branch1]");
        }
        finally
        {
            AppSettings.ShowRevisionGridTooltips.Value = originalTooltips;
            AppSettings.ShowGitNotesColumn.Value = originalNotesColumn;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    public void Revision_grid_message_tooltip_should_request_missing_body_like_the_original()
    {
        bool originalCommitBody = AppSettings.ShowCommitBodyInRevisionGrid;
        try
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = true;
            RevisionGridControl control = new();
            ICommitDataManager commitDataManager = Substitute.For<ICommitDataManager>();
            MessageColumnProvider provider = new(control, new GitRevisionSummaryBuilder(), commitDataManager);
            provider.ApplySettings();
            GitRevision revision = Revision('a', "subject", multiline: true);

            provider.TryGetToolTip(x: null, revision, highlightRef: null, out string? toolTip).Should().BeTrue();

            toolTip.Should().Be("subject" + TranslatedStrings.BodyNotLoaded);
            commitDataManager.Received(1).InitiateDelayedLoadingOfDetails(revision);
        }
        finally
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = originalCommitBody;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.1")]
    public void Revision_grid_message_column_should_mark_annotated_tag_messages_like_the_original()
    {
        bool originalAnnotatedTags = AppSettings.ShowAnnotatedTagsMessages;
        bool originalShowTags = AppSettings.ShowTags;
        try
        {
            AppSettings.ShowAnnotatedTagsMessages.Value = true;
            AppSettings.ShowTags.Value = true;
            RevisionGridControl control = new();
            MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
                .Single(column => column.Name == "Message");
            provider.ApplySettings();
            GitRevision revision = Revision('a', "subject");
            revision.Refs = [new GitRef(null!, revision.ObjectId, "refs/tags/v1.0^{}")];
            Control cell = provider.CreateCell();

            provider.UpdateCell(cell, revision);

            cell.GetVisualDescendants().OfType<RevisionGridRefRenderer.RefLabelControl>()
                .Should().ContainSingle()
                .Which.Label.Should().Be("v1.0 [...]");
        }
        finally
        {
            AppSettings.ShowAnnotatedTagsMessages.Value = originalAnnotatedTags;
            AppSettings.ShowTags.Value = originalShowTags;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_render_loaded_commit_body_like_the_original()
    {
        bool originalCommitBody = AppSettings.ShowCommitBodyInRevisionGrid;
        bool originalNotesColumn = AppSettings.ShowGitNotesColumn.Value;
        try
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = true;
            AppSettings.ShowGitNotesColumn.Value = false;
            RevisionGridControl control = new();
            MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
                .Single(column => column.Name == "Message");
            provider.ApplySettings();
            GitRevision revision = Revision('a', "subject", multiline: true);
            revision.Body = "subject\n\nbody line one\nbody line two";
            revision.Notes = "review note";
            Control cell = provider.CreateCell();

            provider.UpdateCell(cell, revision);

            cell.GetVisualDescendants().OfType<TextBlock>()
                .Single(textBlock => textBlock.Classes.Contains("revision-subject"))
                .Text.Should().Be("subject");
            cell.GetVisualDescendants().OfType<TextBlock>()
                .Single(textBlock => textBlock.Classes.Contains("revision-body"))
                .Text.Should().Be(string.Concat(
                    UIExtensions.FormatBodyAndNotes(revision.Body, revision.Notes)
                        .Split(Delimiters.LineFeed, StringSplitOptions.RemoveEmptyEntries)
                        .Skip(1)
                        .Select(line => " " + line)));
        }
        finally
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = originalCommitBody;
            AppSettings.ShowGitNotesColumn.Value = originalNotesColumn;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_hide_commit_body_when_setting_is_disabled()
    {
        bool originalCommitBody = AppSettings.ShowCommitBodyInRevisionGrid;
        try
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = false;
            RevisionGridControl control = new();
            MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
                .Single(column => column.Name == "Message");
            GitRevision revision = Revision('a', "subject", multiline: true);
            revision.Body = "subject\n\nbody detail";
            Control cell = provider.CreateCell();

            provider.UpdateCell(cell, revision);

            cell.GetVisualDescendants().OfType<TextBlock>()
                .Single(textBlock => textBlock.Classes.Contains("revision-subject"))
                .Text.Should().Be("subject");
            cell.GetVisualDescendants().OfType<TextBlock>()
                .Single(textBlock => textBlock.Classes.Contains("revision-body"))
                .Text.Should().BeEmpty();
        }
        finally
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = originalCommitBody;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_request_missing_body_like_the_original()
    {
        bool originalCommitBody = AppSettings.ShowCommitBodyInRevisionGrid;
        bool originalTooltips = AppSettings.ShowRevisionGridTooltips.Value;
        try
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = true;
            AppSettings.ShowRevisionGridTooltips.Value = false;
            RevisionGridControl control = new();
            ICommitDataManager commitDataManager = Substitute.For<ICommitDataManager>();
            MessageColumnProvider provider = new(control, new GitRevisionSummaryBuilder(), commitDataManager);
            provider.ApplySettings();
            GitRevision revision = Revision('a', "subject", multiline: true);

            provider.UpdateCell(provider.CreateCell(), revision);

            commitDataManager.Received(1).InitiateDelayedLoadingOfDetails(revision);
        }
        finally
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = originalCommitBody;
            AppSettings.ShowRevisionGridTooltips.Value = originalTooltips;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_render_stash_and_autostash_labels_like_the_original()
    {
        RevisionGridControl control = new();
        MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
            .Single(column => column.Name == "Message");
        Control cell = provider.CreateCell();
        GitRevision stash = Revision('a', "On main: saved work");
        stash.ReflogSelector = "refs/stash@{3}";

        provider.UpdateCell(cell, stash);

        cell.GetVisualDescendants().OfType<RevisionGridRefRenderer.RefLabelControl>()
            .Where(label => label.GitRef is null && label.Label == "stash@{3}")
            .Should().ContainSingle();
        cell.GetVisualDescendants().OfType<TextBlock>()
            .Single(textBlock => textBlock.Classes.Contains("revision-subject"))
            .Text.Should().Be("On main: saved work");

        GitRevision autostash = Revision('b', "autostash");
        autostash.IsAutostash = true;
        provider.UpdateCell(cell, autostash);

        cell.GetVisualDescendants().OfType<RevisionGridRefRenderer.RefLabelControl>()
            .Where(label => label.GitRef is null && label.Label == "autostash")
            .Should().ContainSingle();
        cell.GetVisualDescendants().OfType<TextBlock>()
            .Single(textBlock => textBlock.Classes.Contains("revision-subject"))
            .Text.Should().BeEmpty();
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_not_request_commit_details_for_autostash()
    {
        bool originalCommitBody = AppSettings.ShowCommitBodyInRevisionGrid;
        bool originalTooltips = AppSettings.ShowRevisionGridTooltips.Value;
        try
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = true;
            AppSettings.ShowRevisionGridTooltips.Value = false;
            RevisionGridControl control = new();
            ICommitDataManager commitDataManager = Substitute.For<ICommitDataManager>();
            MessageColumnProvider provider = new(control, new GitRevisionSummaryBuilder(), commitDataManager);
            provider.ApplySettings();
            GitRevision revision = Revision('a', "autostash", multiline: true);
            revision.IsAutostash = true;

            provider.UpdateCell(provider.CreateCell(), revision);

            commitDataManager.DidNotReceive().InitiateDelayedLoadingOfDetails(revision);
        }
        finally
        {
            AppSettings.ShowCommitBodyInRevisionGrid.Value = originalCommitBody;
            AppSettings.ShowRevisionGridTooltips.Value = originalTooltips;
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2a")]
    public void Revision_grid_message_column_should_render_fixup_squash_and_amend_markers_like_the_original()
    {
        RevisionGridControl control = new();
        MessageColumnProvider provider = (MessageColumnProvider)control.ColumnProviders
            .Single(column => column.Name == "Message");
        Control cell = provider.CreateCell();
        Image marker = cell.GetVisualDescendants().OfType<Image>()
            .Single(image => image.Classes.Contains("revision-message-marker"));

        foreach (string prefix in new[] { "fixup!", "squash!", "amend!" })
        {
            provider.UpdateCell(cell, Revision('a', $"{prefix} target"));
            marker.IsVisible.Should().BeTrue(prefix);
        }

        provider.UpdateCell(cell, Revision('b', "ordinary commit"));
        marker.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    [Category("P8.6h.1")]
    public void Revision_grid_should_preserve_selection_and_scroll_anchor_while_streaming_rows()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        RevisionGridTestSupport.Accessor accessor = control.GetNativeTestAccessor();
        GitRevision[] initial = [.. Enumerable.Range(1, 80).Select(Revision)];
        accessor.SetRevisions(initial);
        Window window = new()
        {
            Width = 900,
            Height = 160,
            Content = control,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            GitRevision selected = initial[40];
            accessor.Revisions.SelectedItem = selected;
            accessor.Revisions.ScrollIntoView(selected);
            Dispatcher.UIThread.RunJobs();
            ScrollViewer scrollViewer = accessor.Revisions.GetVisualDescendants().OfType<ScrollViewer>().Single();
            double verticalOffset = scrollViewer.Offset.Y;
            verticalOffset.Should().BeGreaterThan(0);
            object? itemsSource = accessor.Revisions.ItemsSource;

            accessor.AppendRevisions(Enumerable.Range(81, 20).Select(Revision));
            Dispatcher.UIThread.RunJobs();

            accessor.Revisions.ItemsSource.Should().BeSameAs(itemsSource);
            accessor.Revisions.SelectedItem.Should().BeSameAs(selected);
            scrollViewer.Offset.Y.Should().Be(verticalOffset);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category("P8.6h.1")]
    public void Revision_grid_should_preserve_pointer_focus_when_streamed_rows_receive_their_final_order()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        RevisionGridTestSupport.Accessor accessor = control.GetNativeTestAccessor();
        GitRevision[] revisions = [Revision(1), Revision(2), Revision(3)];
        accessor.SetRevisions(revisions);
        TextBox otherControl = new();
        Grid host = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Children = { control, otherControl },
        };
        Grid.SetRow(otherControl, 1);
        Window window = new() { Width = 900, Height = 160, Content = host };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            accessor.Revisions.SelectedItem = revisions[1];
            ListBoxItem selectedRow = accessor.Revisions.ContainerFromIndex(1) as ListBoxItem
                ?? throw new InvalidOperationException("The selected revision row was not realized.");
            selectedRow.Focus(NavigationMethod.Pointer).Should().BeTrue();
            accessor.Revisions.IsKeyboardFocusWithin.Should().BeTrue();

            accessor.SetRevisions([revisions[2], revisions[1], revisions[0]]);
            Dispatcher.UIThread.RunJobs();

            accessor.Revisions.SelectedItem.Should().BeSameAs(revisions[1]);
            accessor.Revisions.IsKeyboardFocusWithin.Should().BeTrue();

            otherControl.Focus(NavigationMethod.Pointer).Should().BeTrue();
            accessor.SetRevisions(revisions);
            Dispatcher.UIThread.RunJobs();

            accessor.Revisions.SelectedItem.Should().BeSameAs(revisions[1]);
            otherControl.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [Category("P8.6h.1")]
    public void Revision_grid_should_preserve_home_end_copy_and_patch_drop_routes()
    {
        RevisionGridControl control = new() { UICommandsSource = CreateUICommandsSource() };
        RevisionGridTestSupport.Accessor accessor = control.GetNativeTestAccessor();
        GitRevision[] revisions = [Revision(1), Revision(2), Revision(3)];
        accessor.SetRevisions(revisions);
        Window window = new() { Width = 900, Height = 160, Content = control };
        RecordingClipboard clipboard = new();
        GitExtensions.Shims.WinForms.IClipboard? originalClipboard = TryGetClipboard();
        GitExtensions.Shims.WinForms.ShimHost.Clipboard = clipboard;
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            control.MultiSelect = true;
            accessor.Revisions.SelectedIndex = 1;
            accessor.Revisions.SelectedItems!.Add(revisions[0]);
            RaiseKey(accessor.Revisions, Key.End);
            accessor.Revisions.SelectedItem.Should().BeSameAs(revisions[2]);
            accessor.Revisions.SelectedItems!.Count.Should().Be(1);
            RaiseKey(accessor.Revisions, Key.Home);
            accessor.Revisions.SelectedItem.Should().BeSameAs(revisions[0]);

            accessor.Revisions.SelectedItems!.Add(revisions[2]);
            RaiseKey(accessor.Revisions, Key.C, KeyModifiers.Control);
            clipboard.Text.Should().Be(string.Join(Environment.NewLine, revisions[0].ObjectId, revisions[2].ObjectId));

            DragDrop.GetAllowDrop(accessor.Revisions).Should().BeTrue();
            RevisionGridControl.CanDropPatchFiles(["one.patch", "TWO.PATCH"]).Should().BeTrue();
            RevisionGridControl.CanDropPatchFiles([]).Should().BeFalse();
            RevisionGridControl.CanDropPatchFiles(["one.patch", "notes.txt"]).Should().BeFalse();
        }
        finally
        {
            window.Close();
            GitExtensions.Shims.WinForms.ShimHost.Clipboard = originalClipboard ?? new RecordingClipboard();
        }

        static void RaiseKey(ListBox list, Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            list.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = key,
                KeyModifiers = modifiers,
            });
        }
    }

    private static GitExtensions.Shims.WinForms.IClipboard? TryGetClipboard()
    {
        try
        {
            return GitExtensions.Shims.WinForms.ShimHost.Clipboard;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static ObjectId Id(char value)
        => ObjectId.Parse(new string(value, 40));

    private static IGitUICommandsSource CreateUICommandsSource()
    {
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        IGitModule module = Substitute.For<IGitModule>();
        module.ConfigureCancelledRevisionRead();
        commands.Module.Returns(module);
        commands.GetService(typeof(IHotkeySettingsLoader)).Returns(Substitute.For<IHotkeySettingsLoader>());
        source.UICommands.Returns(commands);
        return source;
    }

    private static GitRevision Revision(char id, string subject, bool multiline = false)
        => new(Id(id))
        {
            Subject = subject,
            Author = "Author",
            HasMultiLineMessage = multiline,
        };

    private static GitRevision Revision(int index)
        => new(ObjectId.Parse(index.ToString("x40")))
        {
            Subject = $"Revision {index}",
            Author = "Author",
        };

    private sealed class RecordingClipboard : GitExtensions.Shims.WinForms.IClipboard
    {
        public string Text { get; set; } = string.Empty;

        public bool ContainsText() => Text.Length > 0;

        public string GetText() => Text;

        public void SetText(string text) => Text = text;
    }
}
