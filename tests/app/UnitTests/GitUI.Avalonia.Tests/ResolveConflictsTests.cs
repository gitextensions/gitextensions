using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Host;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ResolveConflictsTests
{
    private StubMessageBoxHost _messageBoxes = null!;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        // The "no mergetool configured" warning (and similar) must not block the test run.
        _messageBoxes = new StubMessageBoxHost();
        WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false, 69)]
    [TestCase(false, false, 69, false)]
    public async Task OpenMergetool_should_forward_the_real_conflict_files_and_stage_the_host_result(bool closeDuringMerge, bool closeDuringBinaryWarning, int exitCode = 0, bool started = true)
    {
        string root = Path.Combine(Path.GetTempPath(), "GitExtensions.HostMerge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string config = Path.Combine(root, "global.config");
        File.WriteAllText(config, string.Empty);
        string[] names = ["GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM", "GIT_CONFIG_NOSYSTEM"];
        Dictionary<string, string?> previous = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        ExternalToolLauncher previousLauncher = ExternalToolLauncher.TestAccessor.Current;
        TaskCompletionSource<int> toolExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Environment.SetEnvironmentVariable(names[0], config);
            Environment.SetEnvironmentVariable(names[1], config);
            Environment.SetEnvironmentVariable(names[2], "1");
            using GitModuleTestHelper repository = new(nameof(ResolveConflictsTests));
            GitModule module = repository.Module;
            string fileName = closeDuringBinaryWarning ? "file.png" : "file.txt";
            string file = Path.Combine(module.WorkingDir, fileName);
            File.WriteAllText(file, "base\n");
            Git($"add {fileName}");
            Git("commit -qm base");
            Git("checkout -qb other");
            File.WriteAllText(file, "other\n");
            Git("commit -qam other");
            Git("checkout -q -");
            File.WriteAllText(file, "current\n");
            Git("commit -qam current");
            (await module.GitExecutable.ExecuteAsync("merge other", throwOnErrorExit: false)).ExitCode.Should().Be(1);
            module.SetSetting("merge.tool", "owned");
            module.SetSetting("mergetool.owned.path", "/host/tools/merge");
            module.SetSetting("mergetool.owned.cmd", "\"$BASE\" \"$LOCAL\" \"$REMOTE\" \"$MERGED\"");
            int launches = 0;
            ExternalToolLauncher.TestAccessor.Current = new(() => true, command => command,
                (command, directory) =>
                {
                    command.Should().Be(Path.Combine(AppContext.BaseDirectory, "gitextensions-host-tool"));
                    directory.Should().Be(module.WorkingDir);
                    IExecutable executable = Substitute.For<IExecutable>();
                    executable.Start(Arg.Any<ArgumentString>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<bool>(),
                        Arg.Any<Encoding?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
                        .Returns(call =>
                        {
                            string[] paths = Regex.Matches(call.Arg<ArgumentString>().ToString(), "\"([^\"]*)\"")
                                .Select(match => match.Groups[1].Value).ToArray();
                            paths.Should().HaveCount(5);
                            paths[0].Should().Be("/host/tools/merge");
                            foreach (string conflictFile in paths.Skip(1).Take(3))
                            {
                                File.Exists(conflictFile).Should().BeTrue("Git checks out each real conflict side");
                            }

                            paths[4].Should().Be(fileName);
                            DateTime before = File.GetLastWriteTimeUtc(file);
                            File.WriteAllText(file, "resolved by host\n");
                            File.SetLastWriteTimeUtc(file, before.AddSeconds(2));
                            launches++;
                            IProcess process = Substitute.For<IProcess>();
                            process.StandardOutput.Returns(new StreamReader(new MemoryStream()));
                            call.Arg<ArgumentString>().ToString().Should().StartWith("--report-start ");
                            process.StandardError.Returns(started ? "gitextensions-host-tool:started\n" : "Unavailable");
                            process.WaitForExitAsync().Returns(toolExit.Task);
                            process.WaitForExitAsync(Arg.Any<CancellationToken>()).Returns(toolExit.Task);
                            return process;
                        });
                    return executable;
                });
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            using FormResolveConflicts form = new(commands, offerCommit: false);
            form.Show();
            try
            {
                form.ConflictedFiles.ItemCount.Should().Be(1);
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
                        dialog.Close();
                    }
                });
                if (closeDuringBinaryWarning)
                {
                    WinFormsShims.ShimHost.MessageBoxHost = new AvaloniaMessageBoxHost(new ClassicDesktopStyleApplicationLifetime());
                }

                form.OpenMergetool.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                if (closeDuringBinaryWarning)
                {
                    await WaitUntilAsync(() => !form.IsVisible);
                    using CancellationTokenSource closedDeadline = new(TimeSpan.FromSeconds(10));
                    await ThreadHelper.JoinPendingOperationsAsync(closedDeadline.Token);
                    promptOwners.Should().Equal(form);
                    launches.Should().Be(0);
                    module.GitExecutable.GetOutput("ls-files -u").Should().NotBeEmpty();
                    return;
                }

                await WaitUntilAsync(() => launches == 1);
                if (closeDuringMerge)
                {
                    form.Close();
                }

                toolExit.SetResult(exitCode);
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
                await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
                File.ReadAllText(file).Should().Be("resolved by host\n");
                if (exitCode == 69)
                {
                    module.GitExecutable.GetOutput("ls-files -u").Should().NotBeEmpty();
                    _messageBoxes.Messages.Should().HaveCount(started ? 0 : 1);
                    return;
                }

                if (closeDuringMerge)
                {
                    module.GitExecutable.GetOutput("ls-files -u").Should().NotBeEmpty();
                }
                else
                {
                    form.ConflictedFiles.ItemCount.Should().Be(0);
                    module.GitExecutable.GetOutput("ls-files -u").Should().BeEmpty();
                    module.GitExecutable.GetOutput("show :file.txt").Should().Be("resolved by host\n");
                }

                _messageBoxes.Messages.Should().BeEmpty();
            }
            finally
            {
                WinFormsShims.ShimHost.MessageBoxHost = _messageBoxes;
                toolExit.TrySetResult(0);
                form.Close();
            }

            void Git(string arguments) => module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);
        }
        finally
        {
            ExternalToolLauncher.TestAccessor.Current = previousLauncher;
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    [TestCase(true, "theirs")]
    [TestCase(false, "ours")]
    public async Task Missing_side_dialog_should_diff_the_index_versions_without_resolving_the_conflict(bool deletedLocally, string side)
    {
        const string fileName = "conflicted.txt";
        const string baseContent = "base\n";
        const string modifiedContent = "modified\n";
        using ReferenceRepository repository = new();
        GitModule module = repository.Module;
        string targetBase = Path.Combine(module.WorkingDir, ".git", "diffed-base.txt");
        string targetModified = Path.Combine(module.WorkingDir, ".git", "diffed-modified.txt");
        string completed = Path.Combine(module.WorkingDir, ".git", "diff-complete");
        module.SetSetting("diff.guitool", "copy");
        module.SetSetting(
            "difftool.copy.cmd",
            $"cp \"$LOCAL\" \"{targetBase.ToPosixPath()}\" && cp \"$REMOTE\" \"{targetModified.ToPosixPath()}\" && touch \"{completed.ToPosixPath()}\"");
        repository.CreateCommit("base", baseContent, fileName);
        Git("checkout -qb other");
        ModifyOrDelete(!deletedLocally);
        Git("checkout -q -");
        ModifyOrDelete(deletedLocally);
        module.GitExecutable.RunCommand("merge other", throwOnErrorExit: false).Should().BeFalse();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormResolveConflicts form = new(commands, offerCommit: false);
        form.Show();

        TaskDialogPage? page = null;
        FormResolveConflicts.TestAccessor accessor = form.GetTestAccessor();
        accessor.SolveMergeConflictDialogPageCreated = created => page = created;
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            page.Should().NotBeNull();
            page!.Buttons.OfType<TaskDialogCommandLinkButton>()
                .Single(button => button.Text == $"Diff base with modified ({side})")
                .AllowCloseDialog.Should().BeFalse();
            StackPanel diffContent = window.GetVisualDescendants().OfType<Button>()
                .Select(button => button.Content)
                .OfType<StackPanel>()
                .Single(content => content.Children.OfType<AccessText>().Any(text => text.Text == $"Diff base with modified ({side})"));
            diffContent.Children.OfType<TextBlock>().Where(text => text is not AccessText).Should().ContainSingle()
                .Which.Text.Should().Be("Opens the difftool. This dialog stays open, so solve conflict afterwards.");
            Button diff = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content == diffContent);
            diff.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            window.IsVisible.Should().BeTrue();
            window.Close();
        });
        form.ConflictedFiles.SelectedIndex = 0;
        MenuItem chooseSide = deletedLocally ? form.ContextChooseLocal : form.ContextChooseRemote;
        chooseSide.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        await WaitUntilAsync(() => File.Exists(completed));
        File.ReadAllText(targetBase).ReplaceLineEndings("\n").Should().Be(baseContent);
        File.ReadAllText(targetModified).ReplaceLineEndings("\n").Should().Be(modifiedContent);
        (await module.GetConflictAsync(fileName)).Filename.Should().Be(fileName);
        form.Close();

        void ModifyOrDelete(bool delete)
        {
            if (delete)
            {
                Git($"rm -q {fileName}");
                Git("-c user.name=test -c user.email=test@test commit -qm deleted");
            }
            else
            {
                repository.CreateCommit("modified", modifiedContent, fileName);
            }
        }

        void Git(string arguments) => module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);
    }

    [AvaloniaTest]
    public void Missing_side_dialog_should_omit_diff_when_the_base_is_missing()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
            [CreateConflict("conflicted.txt", hasBase: false, hasLocal: true, hasRemote: false)]);
        using FormResolveConflicts form = new(commands, offerCommit: false);
        form.Show();

        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.GetVisualDescendants().OfType<AccessText>().Should()
                .NotContain(text => text.Text!.StartsWith("Diff base with modified", StringComparison.Ordinal));
            window.Close();
        });
        form.ConflictedFiles.SelectedIndex = 0;
        form.ContextChooseRemote.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

        observer.Count.Should().Be(1);
        observer.Failure.Should().BeNull();
        module.DidNotReceiveWithAnyArgs().OpenFilesWithDifftool(null, null, customTool: null);
        form.Close();
    }

    [AvaloniaTest]
    public void Canceling_a_binary_conflict_should_not_reapply_the_previous_answer_or_remember_apply_to_all()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        using FormResolveConflicts form = new(commands);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo resultField = typeof(FormResolveConflicts).GetField("_solveMergeConflictDialogResult", flags)!;
        resultField.SetValue(form, Enum.Parse(resultField.FieldType, "KeepLocal"));
        typeof(FormResolveConflicts).GetField("_solveMergeConflictDialogCheckboxText", flags)!
            .SetValue(form, "Apply to all");
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
            window.Close();
        });

        typeof(FormResolveConflicts).GetMethod("BinaryFilesChooseLocalBaseRemote", flags)!
            .Invoke(form, [CreateConflict("binary.dat", hasBase: true, hasLocal: true, hasRemote: true)]);

        observer.Failure.Should().BeNull();
        observer.Count.Should().Be(1);
        module.DidNotReceive().HandleConflictSelectSide(Arg.Any<string>(), Arg.Any<string>(), out Arg.Any<string>());
        typeof(FormResolveConflicts).GetField("_solveMergeConflictApplyToAll", flags)!.GetValue(form).Should().Be(false);
    }

    [AvaloniaTest]
    [TestCase("ContextChooseBase_Click")]
    [TestCase("ContextChooseLocal_Click")]
    [TestCase("ContextChooseRemote_Click")]
    public void Each_conflict_context_action_should_start_a_fresh_apply_to_all_batch(string handler)
    {
        (IGitUICommands commands, _) = CreateCommands();
        using FormResolveConflicts form = new(commands);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo applyToAll = typeof(FormResolveConflicts).GetField("_solveMergeConflictApplyToAll", flags)!;
        applyToAll.SetValue(form, true);

        typeof(FormResolveConflicts).GetMethod(handler, flags)!.Invoke(form, [form, EventArgs.Empty]);

        applyToAll.GetValue(form).Should().Be(false);
    }

    [AvaloniaTest]
    [TestCase("ChooseBaseOnConflict", "BASE", false)]
    [TestCase("ChooseBaseOnConflict", "BASE", true)]
    [TestCase("ChooseLocalOnConflict", "LOCAL", false)]
    [TestCase("ChooseLocalOnConflict", "LOCAL", true)]
    [TestCase("ChooseRemoteOnConflict", "REMOTE", false)]
    [TestCase("ChooseRemoteOnConflict", "REMOTE", true)]
    public void Choosing_a_conflict_side_should_report_the_failed_file_and_git_error(string handler, string side, bool success)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.HandleConflictSelectSide("a.txt", side, out Arg.Any<string>()).Returns(call =>
        {
            call[2] = "fatal: checkout failed";
            return success;
        });
        using FormResolveConflicts form = new(commands);

        typeof(FormResolveConflicts).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, ["a.txt"]);

        if (success)
        {
            _messageBoxes.Messages.Should().BeEmpty();
        }
        else
        {
            _messageBoxes.Messages.Should().ContainSingle().Which.Should().Contain("a.txt").And.Contain("fatal: checkout failed");
        }
    }

    [AvaloniaTest]
    public void FormResolveConflicts_should_construct()
    {
        (IGitUICommands commands, _) = CreateCommands();

        FormResolveConflicts form = new(commands);

        form.ConflictedFiles.Should().NotBeNull();
        form.merge.IsDefault.Should().BeTrue("Merge is the dialog's accept button");
        form.ContextChooseLocal.Should().NotBeNull("the context menu items keep their WinForms names");
        form.customMergetool.IsVisible.Should().BeTrue("custom merge tools share the portable provider");
        form.fileHistoryToolStripMenuItem.IsVisible.Should().BeTrue("the file history shell is ported");
        form.progressBar.IsVisible.Should().BeFalse();
        form.FindControl<GitUI.UserControls.GotoUserManualControl>("gotoUserManualControl1").Should().NotBeNull();
    }

    [AvaloniaTest]
    public void Load_should_list_the_conflicts_and_describe_the_selected_one()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: false, hasRemote: true),
        ]);

        FormResolveConflicts form = new(commands);
        form.Show();

        form.ConflictedFiles.ItemCount.Should().Be(2);
        form.ConflictedFiles.SelectedIndex.Should().Be(0, "the first conflict is preselected like in WinForms");
        form.conflictDescription.Text.Should().Contain("changed both locally");
        form.conflictDescription.Bounds.Height.Should().BeGreaterThanOrEqualTo(form.conflictDescription.TextLayout.Height);
        form.conflictDescription.TextLayout.TextLines.Should().OnlyContain(line => !line.HasCollapsed && !line.HasOverflowed);
        form.localFileName.Text.Should().Be("a.txt");
        form.baseFileName.Text.Should().Be("a.txt");
        form.remoteFileName.Text.Should().Be("a.txt");
        form.labelLocalCurrent.Text.Should().Be("Local/current\u00A0(ours)", "a merge, not a rebase, is in progress");
        form.labelRemoteIncoming.Text.Should().Be("Remote/incoming\u00A0(theirs)");
    }

    [AvaloniaTest]
    public void Filename_header_should_sort_conflicts_in_both_directions()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("z.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
        ]);
        using FormResolveConflicts form = new(commands);
        form.Show();
        try
        {
            form.ConflictedFiles.Items.Cast<ConflictData>().Select(file => file.Filename)
                .Should().Equal("z.txt", "a.txt");
            Control? header = form.FindControl<Control>("FileName");
            header.Should().NotBeNull();
            ITranslation translation = Substitute.For<ITranslation>();
            form.AddTranslationItems(translation);
            translation.Received(1).AddTranslationItem(nameof(FormResolveConflicts), "FileName", "HeaderText", "Filename");
            Control author = form.FindControl<Control>("authorDataGridViewTextBoxColumn1")!;
            author.IsVisible.Should().BeFalse();
            translation.DidNotReceive().AddTranslationItem(nameof(FormResolveConflicts), "authorDataGridViewTextBoxColumn1", "HeaderText", Arg.Any<string>());
            form.TranslateItems(translation);
            translation.DidNotReceive().TranslateItem(nameof(FormResolveConflicts), "authorDataGridViewTextBoxColumn1", "HeaderText", Arg.Any<Func<string>>());
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Point position = header!.TranslatePoint(new Point(2, header.Bounds.Height / 2), form)!.Value;
            Visual hit = form.InputHitTest(position).Should().BeAssignableTo<Visual>(
                "the header bounds {0} at {1} are in the window bounds {2}", header.Bounds, position, form.Bounds).Which;
            hit.GetSelfAndVisualAncestors().Should().Contain(header, "the whole filename header is clickable");

            form.MouseMove(position, RawInputModifiers.None);
            form.MouseDown(position, MouseButton.Left, RawInputModifiers.None);
            form.MouseUp(position, MouseButton.Left, RawInputModifiers.None);
            form.ConflictedFiles.Items.Cast<ConflictData>().Select(file => file.Filename)
                .Should().Equal("a.txt", "z.txt");

            form.MouseDown(position, MouseButton.Left, RawInputModifiers.None);
            form.MouseUp(position, MouseButton.Left, RawInputModifiers.None);
            form.ConflictedFiles.Items.Cast<ConflictData>().Select(file => file.Filename)
                .Should().Equal("z.txt", "a.txt");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Selecting_the_deleted_side_should_update_the_description()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: false, hasRemote: true),
        ]);

        FormResolveConflicts form = new(commands);
        form.Show();

        form.ConflictedFiles.SelectedIndex = 1;

        form.conflictDescription.Text.Should().Contain("deleted locally");
        form.localFileName.Text.Should().Be("deleted");
        form.remoteFileName.Text.Should().Be("b.txt");
    }

    [AvaloniaTest]
    public void Conflict_selection_should_show_a_wait_cursor_during_the_menu_query_and_restore_it([Values] bool queryFails)
    {
        using AppSettingsTestScope settings = new();
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: true, hasRemote: true),
        ]);
        string root = Path.Combine(Path.GetTempPath(), "GitExtensions.ConflictCursor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "b.txt"));
        module.WorkingDir.Returns(root);
        FormResolveConflicts form = new(commands);
        try
        {
            form.Show();
            Cursor? previous = form.Cursor;
            List<Cursor?> queriedCursors = [];
            module.IsSubmodule("b.txt").Returns(_ =>
            {
                queriedCursors.Add(form.Cursor);
                if (queryFails)
                {
                    throw new IOException("Owned conflict query failure");
                }

                return false;
            });
            Action select = () => form.ConflictedFiles.SelectedIndex = 1;
            if (queryFails)
            {
                select.Should().Throw<IOException>().WithMessage("Owned conflict query failure");
            }
            else
            {
                select();
                form.localFileName.Text.Should().Be("b.txt");
            }

            queriedCursors.Should().ContainSingle().Which.Should().NotBeNull();
            queriedCursors[0]!.ToString().Should().Contain(nameof(StandardCursorType.Wait));
            form.Cursor.Should().BeSameAs(previous);
        }
        finally
        {
            form.Close();
            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    public void Selecting_a_file_deleted_on_both_sides_should_replace_the_previous_conflict_description()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: false, hasRemote: false),
        ]);
        FormResolveConflicts form = new(commands);
        form.Show();
        try
        {
            form.conflictDescription.Text.Should().Contain("changed both locally");
            form.ConflictedFiles.SelectedIndex = 1;
            form.conflictDescription.Text.Should().Contain("deleted both locally").And.NotContain("changed both");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Selecting_an_unclassified_conflict_should_clear_the_previous_description()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: false, hasLocal: true, hasRemote: false),
        ]);
        FormResolveConflicts form = new(commands);
        form.Show();
        try
        {
            form.conflictDescription.Text.Should().Contain("changed both locally");
            form.ConflictedFiles.SelectedIndex = 1;
            form.conflictDescription.Text.Should().BeEmpty();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Selecting_multiple_conflicts_should_reduce_the_available_commands()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: false, hasRemote: true),
        ]);

        FormResolveConflicts form = new(commands);
        form.Show();

        form.ContextOpenLocalWith.IsEnabled.Should().BeTrue("a single conflict is selected");

        form.ConflictedFiles.SelectAll();

        form.ContextOpenLocalWith.IsEnabled.Should().BeFalse("open/save commands need a single selection");
        form.ContextChooseLocal.IsEnabled.Should().BeTrue("choosing a side works for many files at once");
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Opening_a_second_conflict_side_should_keep_the_first_copy()
    {
        using ReferenceRepository repository = new();
        GitModule module = repository.Module;
        module.SetSetting("core.autocrlf", "false");
        string fileName = $"conflict-side-{Guid.NewGuid():N}.txt";
        const string baseContent = "base side\n";
        const string localContent = "current side\n";
        repository.CreateCommit("base", baseContent, fileName);
        Git("checkout -qb other");
        repository.CreateCommit("other", "other side\n", fileName);
        Git("checkout -q -");
        repository.CreateCommit("current", localContent, fileName);
        module.GitExecutable.RunCommand("merge other", throwOnErrorExit: false).Should().BeFalse();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        List<string> opened = [];
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenAs).Returns(call =>
        {
            opened.Add(call.Arg<string>());
            return true;
        });
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        IExecutable? previousExecutable = OsShellUtil.TestAccessor.MockExecutable;
        string previousDirectory = Environment.CurrentDirectory;
        using FormResolveConflicts form = new(commands, offerCommit: false);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            OsShellUtil.TestAccessor.MockExecutable = null;
            form.Show();
            form.ConflictedFiles.ItemCount.Should().Be(1);

            form.ContextOpenBaseWith.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            opened.Should().ContainSingle();
            File.ReadAllText(opened[0]).Should().Be(baseContent);

            form.ContextOpenLocalWith.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            opened.Should().HaveCount(2);
            File.ReadAllText(opened[0]).Should().Be(baseContent, "the first viewer may read its export again after another side is opened");
            File.ReadAllText(opened[1]).Should().Be(localContent);
            opened.Distinct().Should().HaveCount(2);
            opened.Select(Path.GetFileName).Should().Equal(fileName, fileName);
        }
        finally
        {
            form.Close();
            OsShellUtil.TestAccessor.MockExecutable = previousExecutable;
            shellField.SetValue(null, previousShell);
            Environment.CurrentDirectory = previousDirectory;
            foreach (string path in opened.Distinct())
            {
                File.Delete(path);
                if (Path.GetDirectoryName(path) is string directory
                    && Path.GetFileName(directory).StartsWith("gitextensions-open-", StringComparison.Ordinal))
                {
                    Directory.Delete(directory);
                }
            }
        }

        void Git(string arguments) => module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    public void Open_conflict_side_should_launch_the_file_only_after_successful_export(bool hasConflict, bool destinationBlocked)
    {
        using TranslationTestScope translation = new("");
        using ReferenceRepository repository = new();
        GitModule module = repository.Module;
        module.SetSetting("core.autocrlf", "false");
        string fileName = $"conflict-source-{Guid.NewGuid():N}.txt";
        string exportPath = Path.Combine(Path.GetTempPath(), fileName);
        const string localContent = "current side\n";
        const string previousExport = "an earlier export\n";
        repository.CreateCommit("base", "base side\n", fileName);
        Git("checkout -qb other");
        repository.CreateCommit("other", "other side\n", fileName);
        Git("checkout -q -");
        repository.CreateCommit("current", localContent, fileName);
        module.GitExecutable.RunCommand("merge other", throwOnErrorExit: false).Should().BeFalse();
        module.GitExecutable.GetOutput("ls-files -u").Should().Contain(fileName);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        List<string> opened = [];
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(Arg.Any<string>(), WinFormsShims.OsShellLaunchKind.OpenAs).Returns(call =>
        {
            opened.Add(call.Arg<string>());
            return true;
        });
        FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField("_osShell", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        IExecutable? previousExecutable = OsShellUtil.TestAccessor.MockExecutable;
        string previousDirectory = Environment.CurrentDirectory;
        using FormResolveConflicts form = new(commands, offerCommit: false);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            OsShellUtil.TestAccessor.MockExecutable = null;
            form.Show();
            form.ConflictedFiles.ItemCount.Should().Be(1);
            form.ContextOpenLocalWith.IsEnabled.Should().BeTrue();
            if (!hasConflict)
            {
                File.WriteAllText(Path.Combine(module.WorkingDir, fileName), "resolved\n");
                Git($"add -- {fileName}");
                module.GitExecutable.GetOutput("ls-files -u").Should().BeEmpty();
                File.WriteAllText(exportPath, previousExport);
            }

            if (destinationBlocked)
            {
                Directory.CreateDirectory(exportPath);
            }

            form.ContextOpenLocalWith.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            if (destinationBlocked)
            {
                Directory.Exists(exportPath).Should().BeTrue();
            }
            else if (!hasConflict)
            {
                File.ReadAllText(exportPath).Should().Be(previousExport);
            }
            else
            {
                File.Exists(exportPath).Should().BeFalse();
            }

            string[] errors = _messageBoxes.Messages.Where(message => message.StartsWith("Open temporary file failed.", StringComparison.Ordinal)).ToArray();
            errors.Should().HaveCount(hasConflict ? 0 : 1);
            if (!hasConflict)
            {
                errors.Should().ContainSingle().Which.Should().Contain(fileName);
            }

            opened.Should().HaveCount(hasConflict ? 1 : 0);
            if (hasConflict)
            {
                Path.GetFileName(opened[0]).Should().Be(fileName);
                File.ReadAllText(opened[0]).Should().Be(localContent);
            }
        }
        finally
        {
            form.Close();
            OsShellUtil.TestAccessor.MockExecutable = previousExecutable;
            shellField.SetValue(null, previousShell);
            Environment.CurrentDirectory = previousDirectory;
            foreach (string path in opened)
            {
                File.Delete(path);
                string directory = Path.GetDirectoryName(path)!;
                if (Path.GetFileName(directory).StartsWith("gitextensions-open-", StringComparison.Ordinal))
                {
                    Directory.Delete(directory);
                }
            }

            if (Directory.Exists(exportPath))
            {
                Directory.Delete(exportPath);
            }
            else
            {
                File.Delete(exportPath);
            }
        }

        void Git(string arguments) => module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("New")]
    [TestCase("Overwrite")]
    [TestCase("Cancel")]
    [TestCase("Stage gone")]
    [TestCase("Stage gone with new path")]
    [TestCase("Blocked")]
    [TestCase("Blocked with different name")]
    [TestCase("Dismissed")]
    public void Save_conflict_side_should_publish_only_a_successful_export(string action)
    {
        using TranslationTestScope translation = new("");
        using ReferenceRepository repository = new();
        GitModule module = repository.Module;
        module.SetSetting("core.autocrlf", "false");
        const string fileName = "conflict-source.txt";
        const string localContent = "current side\n";
        const string previousExport = "an earlier export\n";
        repository.CreateCommit("base", "base side\n", fileName);
        Git("checkout -qb other");
        repository.CreateCommit("other", "other side\n", fileName);
        Git("checkout -q -");
        repository.CreateCommit("current", localContent, fileName);
        module.GitExecutable.RunCommand("merge other", throwOnErrorExit: false).Should().BeFalse();
        module.GitExecutable.GetOutput("ls-files -u").Should().Contain(fileName);

        DirectoryInfo exportDirectory = Directory.CreateTempSubdirectory("GitExtensions.ConflictSave-");
        bool destinationBlocked = action is "Blocked" or "Blocked with different name";
        string destinationName = action == "Blocked with different name" ? "chosen-file.txt" : fileName;
        string destination = Path.Combine(exportDirectory.FullName, destinationName);
        bool hasExistingFile = action is "Overwrite" or "Cancel" or "Stage gone" or "Dismissed";
        FormResolveConflicts? choosingForm = null;
        bool successful = action is "New" or "Overwrite";
        if (hasExistingFile)
        {
            File.WriteAllText(destination, previousExport);
        }

        IStorageProvider storage = Substitute.For<IStorageProvider>();
        IStorageFile file = Substitute.For<IStorageFile>();
        Uri destinationUri = new(destination);
        file.Path.Returns(destinationUri);
        storage.TryGetFileFromPathAsync(destinationUri).Returns(file);
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(call =>
        {
            call.Arg<FilePickerSaveOptions>().SuggestedFileName.Should().Be(fileName);
            return Task.FromResult(ChooseDestination() ? file : null);
        });
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(storage);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        string previousDirectory = Environment.CurrentDirectory;
        using FormResolveConflicts form = new(commands, offerCommit: false);
        choosingForm = form;
        try
        {
            form.Show();
            form.ConflictedFiles.ItemCount.Should().Be(1);
            form.ContextSaveLocalAs.IsEnabled.Should().BeTrue();

            form.ContextSaveLocalAs.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            if (destinationBlocked)
            {
                Directory.Exists(destination).Should().BeTrue();
            }
            else if (successful || hasExistingFile)
            {
                File.ReadAllText(destination).Should().Be(successful ? localContent : previousExport);
            }
            else
            {
                File.Exists(destination).Should().BeFalse();
            }

            Directory.EnumerateFileSystemEntries(exportDirectory.FullName).Should().Equal(
                successful || hasExistingFile || destinationBlocked ? new[] { destination } : []);
            string[] errors = _messageBoxes.Messages
                .Where(message => message.StartsWith("Save file failed.", StringComparison.Ordinal)).ToArray();
            errors.Should().HaveCount(successful || action is "Cancel" or "Dismissed" ? 0 : 1);
            if (action is "Stage gone" or "Stage gone with new path")
            {
                errors.Should().ContainSingle().Which.Should().Contain(fileName);
            }
            else
            {
                module.GitExecutable.GetOutput("ls-files -u").Should().Contain(fileName);
            }

            if (action == "Blocked with different name")
            {
                errors.Should().ContainSingle().Which.Should().Contain(fileName).And.Contain(destinationName);
            }
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }

            Environment.CurrentDirectory = previousDirectory;
            TestDirectory.Delete(exportDirectory.FullName);
        }

        bool ChooseDestination()
        {
            if (action == "Dismissed")
            {
                choosingForm!.Close();
            }

            if (action is "Stage gone" or "Stage gone with new path")
            {
                File.WriteAllText(Path.Combine(module.WorkingDir, fileName), "resolved\n");
                Git($"add -- {fileName}");
                module.GitExecutable.GetOutput("ls-files -u").Should().BeEmpty();
            }

            if (destinationBlocked)
            {
                Directory.CreateDirectory(destination);
            }

            return action != "Cancel";
        }

        void Git(string arguments) => module.GitExecutable.RunCommand(arguments).Should().BeTrue(arguments);
    }

    [AvaloniaTest]
    public void File_history_menu_item_should_open_the_selected_conflicts_history()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
        ]);

        FormResolveConflicts form = new(commands);
        form.Show();
        try
        {
            form.fileHistoryToolStripMenuItem.IsVisible.Should().BeTrue();
            form.fileHistoryToolStripMenuItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.MenuItem.ClickEvent));

            commands.Received(1).StartFileHistoryDialog(form, "a.txt");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Custom_mergetool_item_should_launch_the_selected_tool_for_the_conflict()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
        ]);

        FormResolveConflicts form = new(commands);
        form.Show();
        try
        {
            form.customMergetool.Tag = "meld";
            form.customMergetool.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));

            await WaitUntilAsync(() => module.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(IGitModule.RunMergeTool)));
            module.Received(1).RunMergeTool("a.txt", "meld");
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("repeat")]
    [TestCase("close")]
    [TestCase("change repository")]
    public async Task Custom_mergetool_sequence_should_keep_the_original_repository_and_window(string change)
    {
        string originalDirectory = Environment.CurrentDirectory;
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetConflictsAsync(Arg.Any<string?>()).Returns(
        [
            CreateConflict("a.txt", hasBase: true, hasLocal: true, hasRemote: true),
            CreateConflict("b.txt", hasBase: true, hasLocal: true, hasRemote: true),
        ]);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        using ManualResetEventSlim release = new();
        TaskCompletionSource<string> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> launched = new();
        module.When(candidate => candidate.RunMergeTool(Arg.Any<string>(), "meld"))
            .Do(call =>
            {
                launched.Enqueue(call.ArgAt<string>(0));
                if (started.TrySetResult(Environment.CurrentDirectory))
                {
                    release.Wait(deadline.Token);
                }
            });

        using FormResolveConflicts form = new(commands, offerCommit: false);
        form.Show();
        try
        {
            form.ConflictedFiles.SelectedItems!.Add(form.ConflictedFiles.Items[1]!);
            form.customMergetool.Tag = "meld";
            form.customMergetool.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            (await started.Task.WaitAsync(deadline.Token)).Should().Be(originalDirectory);
            launched.Should().Equal("a.txt");
            Environment.CurrentDirectory.Should().Be(originalDirectory);
            if (change == "repeat")
            {
                form.IsEnabled.Should().BeFalse();
                form.ClickControl(form.FindControl<Button>("startMergetool")!);
            }
            else if (change == "close")
            {
                form.Close();
            }
            else
            {
                IGitModule replacement = CreateCommands().Module;
                commands.Module.Returns(replacement);
            }

            release.Set();
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            string[] expected = change == "repeat" ? ["a.txt", "b.txt"] : ["a.txt"];
            launched.Should().Equal(expected);
        }
        finally
        {
            release.Set();
            Environment.CurrentDirectory = originalDirectory;
            form.Close();
        }
    }

    [Test]
    public void HandleMergeConflicts_should_open_the_resolve_dialog_for_a_conflicted_merge()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.InTheMiddleOfConflictedMerge().Returns(true);

        bool original = AppSettings.DontConfirmResolveConflicts.Value;
        try
        {
            // Answer the "solve conflicts now?" question without showing it.
            AppSettings.DontConfirmResolveConflicts.Value = true;

            bool result = MergeConflictHandler.HandleMergeConflicts(commands, owner: null, offerCommit: false, offerUpdateSubmodules: false);

            result.Should().BeTrue();
            commands.Received(1).StartResolveConflictsDialog(null, false);
        }
        finally
        {
            AppSettings.DontConfirmResolveConflicts.Value = original;
        }
    }

    [Test]
    public void HandleMergeConflicts_should_continue_a_conflicted_patch_after_resolution()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.InTheMiddleOfConflictedMerge().Returns(true);
        module.InTheMiddleOfPatch().Returns(true);

        bool original = AppSettings.DontConfirmResolveConflicts.Value;
        try
        {
            AppSettings.DontConfirmResolveConflicts.Value = true;

            bool result = MergeConflictHandler.HandleMergeConflicts(commands, owner: null, offerCommit: false, offerUpdateSubmodules: false);

            result.Should().BeTrue();
            commands.Received(1).StartResolveConflictsDialog(null, false);
            commands.Received(1).StartApplyPatchDialog(null);
            _messageBoxes.Messages.Should().Contain("You are in the middle of a patch apply, continue patch apply?");
        }
        finally
        {
            AppSettings.DontConfirmResolveConflicts.Value = original;
        }
    }

    [Test]
    public void HandleMergeConflicts_should_do_nothing_for_a_clean_working_tree()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.InTheMiddleOfConflictedMerge().Returns(false);

        bool result = MergeConflictHandler.HandleMergeConflicts(commands, owner: null, offerCommit: false, offerUpdateSubmodules: false);

        result.Should().BeFalse();
        commands.DidNotReceive().StartResolveConflictsDialog(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<bool>());
        commands.DidNotReceive().UpdateSubmodules(Arg.Any<WinFormsShims.IWin32Window?>());
    }

    [Test]
    public void HandleMergeConflicts_should_offer_updating_submodules_when_asked_to()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.InTheMiddleOfConflictedMerge().Returns(false);

        MergeConflictHandler.HandleMergeConflicts(commands, owner: null, offerCommit: false, offerUpdateSubmodules: true);

        commands.Received(1).UpdateSubmodules(null);
    }

    [AvaloniaTest]
    [TestCase("KeepBase", "CheckForBaseRevision")]
    [TestCase("KeepLocal", "CheckForLocalRevision")]
    [TestCase("KeepRemote", "CheckForRemoteRevision")]
    public void Desktop_route_should_open_and_delete_the_missing_conflict_side(string preference, string check)
    {
        using GitModuleTestHelper repository = new(nameof(ResolveConflictsTests));
        GitModule module = repository.Module;
        const string fileName = "sample.txt";
        string path = Path.Combine(module.WorkingDir, fileName);
        File.WriteAllText(path, "content");
        module.GitExecutable.RunCommand("add -- sample.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit -qm base").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormResolveConflicts form = new(commands, offerCommit: false);
        ConflictData item = CreateConflict(fileName, preference != "KeepBase", preference != "KeepLocal", preference != "KeepRemote");
        form.ConflictedFiles.Items.Add(item);
        form.ConflictedFiles.SelectedIndex = 0;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        using DesktopRouteTests.RecordingShell shell = new();
        typeof(FormResolveConflicts).GetMethod("openToolStripMenuItem_Click", flags)!.Invoke(form, [form, EventArgs.Empty]);
        shell.Targets.Should().ContainSingle().Which.Should().Be(path);

        FieldInfo result = typeof(FormResolveConflicts).GetField("_solveMergeConflictDialogResult", flags)!;
        result.SetValue(form, Enum.Parse(result.FieldType, preference));
        typeof(FormResolveConflicts).GetField("_solveMergeConflictApplyToAll", flags)!.SetValue(form, true);
        typeof(FormResolveConflicts).GetField("_solveMergeConflictDialogCheckboxText", flags)!.SetValue(form, "Apply to all");
        typeof(FormResolveConflicts).GetMethod(check, flags)!.Invoke(form, [item]);
        File.Exists(path).Should().BeFalse();
        module.GitExecutable.GetOutput("ls-files -- sample.txt").Should().BeEmpty();
    }

    [AvaloniaTest]
    public void Desktop_route_should_use_the_native_document_script_only_on_Windows()
    {
        using GitModuleTestHelper repository = new(nameof(ResolveConflictsTests));
        GitModule module = repository.Module;
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormResolveConflicts form = new(commands, offerCommit: false);
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        string directory = Path.Join(Path.GetDirectoryName(WinFormsShims.Application.ExecutablePath), "Diff-Scripts");
        string scriptName = $"test-{Guid.NewGuid():N}.js";
        string script = Path.Join(directory, scriptName);
        Dictionary<string, string> scripts = (Dictionary<string, string>)typeof(FormResolveConflicts).GetField("_mergeScripts", flags)!.GetValue(form)!;
        scripts[".doc"] = scriptName;
        string[] sides = ["base", "local", "remote"];
        string[] paths = [.. sides.Select(side => Path.Join(module.WorkingDir, side))];
        File.WriteAllText(Path.Join(module.WorkingDir, "sample.doc"), "work tree");
        foreach (string side in paths)
        {
            File.WriteAllText(side, "conflict side");
        }

        // WScript rejects long relative paths before resolving '..'. Use the normal script directory.
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(script, """WScript.CreateObject("Scripting.FileSystemObject").CreateTextFile(WScript.Arguments(0) + ".seen").Close();""");
        }

        try
        {
            object? handled = typeof(FormResolveConflicts).GetMethod("TryMergeWithScript", flags)!
                .Invoke(form, ["sample.doc", paths[0], paths[1], paths[2]]);
            handled.Should().Be(OperatingSystem.IsWindows());
            if (OperatingSystem.IsWindows())
            {
                string marker = Path.Join(module.WorkingDir, "sample.doc.seen");
                SpinWait.SpinUntil(() => File.Exists(marker), TimeSpan.FromSeconds(10)).Should().BeTrue();
            }
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                File.Delete(script);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            _messageBoxes.Messages.First().Should().Contain(scriptName);
            _messageBoxes.Messages.Should().HaveCount(3);
            paths.Should().OnlyContain(path => !File.Exists(path));
        }
        else
        {
            _messageBoxes.Messages.Should().BeEmpty();
            paths.Should().OnlyContain(path => File.Exists(path));
        }
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(Path.GetTempPath());
        module.InTheMiddleOfConflictedMerge().Returns(true);
        module.InTheMiddleOfRebase().Returns(false);
        module.InTheMiddleOfPatch().Returns(false);
        module.IsSubmodule(Arg.Any<string>()).Returns(false);
        module.GetConflictsAsync(Arg.Any<string?>()).Returns([]);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        return (commands, module);
    }

    private static ConflictData CreateConflict(string filename, bool hasBase, bool hasLocal, bool hasRemote)
    {
        // A missing side has no file name, like the "git ls-files -u" parser produces.
        return new ConflictData(
            new ConflictedFileData(ObjectId.WorkTreeId, hasBase ? filename : null!),
            new ConflictedFileData(ObjectId.WorkTreeId, hasLocal ? filename : null!),
            new ConflictedFileData(ObjectId.WorkTreeId, hasRemote ? filename : null!));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime timeout = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < timeout)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the asynchronous command should complete within the timeout");
    }

    /// <summary>Answers every message box with its default-affirmative result.</summary>
    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<string> Messages { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add(text ?? string.Empty);
            return buttons switch
            {
                WinFormsShims.MessageBoxButtons.YesNo or WinFormsShims.MessageBoxButtons.YesNoCancel => WinFormsShims.DialogResult.Yes,
                _ => WinFormsShims.DialogResult.OK,
            };
        }
    }
}
