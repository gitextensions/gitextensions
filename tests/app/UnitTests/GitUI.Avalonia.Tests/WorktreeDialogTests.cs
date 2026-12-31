using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform.Desktop;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.WorktreeDialog;
using GitUI.Compat;
using GitUI.LeftPanel;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class WorktreeDialogTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void Worktree_buttons_should_use_the_distinct_disabled_caption_colors_in_light()
    {
        using FormManageWorktree form = new() { RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light };
        form.GetTestAccessor().SetWorktrees([]);
        form.Show();
        Dispatcher.UIThread.RunJobs();

        CheckCaption("buttonDeleteSelectedWorktree", Color.FromRgb(85, 85, 85));
        CheckCaption("buttonOpenSelectedWorktree", Color.FromRgb(85, 85, 85));
        CheckCaption("buttonPruneWorktrees", Color.FromRgb(160, 160, 160));
        return;

        void CheckCaption(string name, Color expected)
        {
            Button button = form.FindControl<Button>(name)!;
            button.IsEnabled.Should().BeFalse();
            button.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(expected);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormCreateWorktree_should_align_both_edits_and_paint_the_entire_footer(bool dark)
    {
        using FormCreateWorktree form = new()
        {
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        double left = accessor.Branches.TranslatePoint(default, form)!.Value.X;
        accessor.WorktreeDirectory.TranslatePoint(default, form)!.Value.X.Should().BeApproximately(left, 1);
        accessor.NewBranchName.Classes.Should().Contain("gitextensions-native-disabled-edit");
        form.FindControl<TextBox>("txtNewBranchName")!.TranslatePoint(default, form)!.Value.X.Should().BeApproximately(left, 1);

        StackPanel footer = form.FindControl<StackPanel>("ControlsPanel")!;
        DockPanel dock = (DockPanel)footer.Parent!;
        dock.Bounds.Width.Should().BeGreaterThan(footer.Bounds.Width);
        dock.Background.Should().NotBeNull().And.BeSameAs(footer.Background);
        form.FindControl<Border>("MainPanel")!.Background.Should().NotBeSameAs(footer.Background);
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_update_the_target_path_and_validation_from_the_selected_mode()
    {
        string mainPath = Path.Combine(Path.GetTempPath(), $"gitextensions-worktree-{Guid.NewGuid():N}");
        IGitModule module = Substitute.For<IGitModule>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        FormCreateWorktree form = new(commands, mainPath);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        IGitRef feature = CreateBranch("feature");
        IGitRef topic = CreateBranch("topic/test");

        accessor.SetBranches([feature, topic]);

        accessor.Branches.SelectedItem.Should().BeSameAs(feature);
        accessor.WorktreeDirectory.Text.Should().Be($"{mainPath}_feature");
        accessor.Create.IsEnabled.Should().BeTrue();

        accessor.SelectNewBranch("topic/test");

        accessor.WorktreeDirectory.Text.Should().Be($"{mainPath}_topic_test");
        accessor.Create.IsEnabled.Should().BeFalse("an existing branch cannot be recreated");
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_replace_native_invalid_filename_characters_in_the_target()
    {
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(Substitute.For<IGitModule>());
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        string root = Path.Combine(Path.GetTempPath(), "worktree");
        using FormCreateWorktree form = new(commands, root);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        accessor.SetBranches([CreateBranch("main")]);
        accessor.SelectNewBranch("feature/topic");
        accessor.WorktreeDirectory.Text.Should().Be($"{root}_feature_topic");
        accessor.SelectNewBranch("feature&topic");
        accessor.WorktreeDirectory.Text.Should().Be($"{root}_feature&topic");
    }

    [AvaloniaTest]
    public async Task FormCreateWorktree_should_reject_the_checked_out_branch_as_a_new_branch()
    {
        string mainPath = Path.Combine(Path.GetTempPath(), $"gitextensions-worktree-{Guid.NewGuid():N}");
        IGitModule module = Substitute.For<IGitModule>();
        IGitRef current = CreateBranch("main");
        IGitRef feature = CreateBranch("feature");
        module.GetSelectedBranch().Returns("main");
        module.GetRefs(RefsFilter.Heads).Returns([current, feature]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        FormCreateWorktree form = new(commands, mainPath);
        form.Show();
        try
        {
            ComboBox branches = form.FindControl<ComboBox>("cbxBranches")!;
            Stopwatch timeout = Stopwatch.StartNew();
            while (branches.ItemCount == 0 && timeout.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(10);
            }

            branches.Items.Should().ContainSingle().Which.Should().BeSameAs(feature);
            form.FindControl<RadioButton>("rbCheckoutExistingBranch")!.IsFocused.Should().BeTrue();
            form.FindControl<RadioButton>("rbCreateNewBranch")!.IsChecked = true;
            TextBox name = form.FindControl<TextBox>("txtNewBranchName")!;
            Button create = form.FindControl<Button>("btnCreateWorktree")!;
            name.Text = current.Name;
            Dispatcher.UIThread.RunJobs();

            create.IsEnabled.Should().BeFalse("the checked-out branch is still an existing branch");

            name.Text = "new-branch";
            Dispatcher.UIThread.RunJobs();
            create.IsEnabled.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_normalise_a_new_branch_before_creation()
    {
        bool originalAutoNormalise = AppSettings.AutoNormaliseBranchName.Value;
        try
        {
            AppSettings.AutoNormaliseBranchName.Value = true;
            string mainPath = Path.Combine(Path.GetTempPath(), $"gitextensions-worktree-{Guid.NewGuid():N}");
            IGitModule module = Substitute.For<IGitModule>();
            IGitBranchNameNormaliser normaliser = Substitute.For<IGitBranchNameNormaliser>();
            normaliser.Normalise("feature branch", Arg.Any<GitBranchNameOptions>()).Returns("feature-branch");
            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(normaliser);
            FormCreateWorktree form = new(commands, mainPath);
            WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();

            accessor.SelectNewBranch("feature branch");
            accessor.NewBranchName.RaiseEvent(new FocusChangedEventArgs(InputElement.LostFocusEvent));

            accessor.NewBranchName.Text.Should().Be("feature-branch");
            normaliser.Received(1).Normalise("feature branch", Arg.Any<GitBranchNameOptions>());
        }
        finally
        {
            AppSettings.AutoNormaliseBranchName.Value = originalAutoNormalise;
        }
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_fall_back_to_new_branch_mode_when_no_existing_branch_is_available()
    {
        FormCreateWorktree form = new();
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();

        accessor.SetBranches([]);

        accessor.CheckoutExisting.IsEnabled.Should().BeFalse();
        accessor.CreateNew.IsChecked.Should().BeTrue();
        accessor.NewBranchName.IsEnabled.Should().BeTrue();
        accessor.Create.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase(null, "--linked", true)]
    [TestCase("created", "--linked", true)]
    [TestCase("created existing", "ordinary-path", false)]
    public void FormCreateWorktree_should_pass_the_directory_and_branch_as_literal_arguments(string? newBranch, string directoryName, bool shouldSucceed)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AutoNormaliseBranchName.Value = false;
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m initial").Should().BeTrue();
        module.GitExecutable.RunCommand("branch existing").Should().BeTrue();
        IGitRef existing = module.GetRefs(RefsFilter.Heads).Single(reference => reference.LocalName == "existing");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        ExecutionResult? result = null;
        commands.StartGitCommandProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<ArgumentString>())
            .Returns(call =>
            {
                ExecutionResult commandResult = module.GitExecutable.Execute(call.ArgAt<ArgumentString>(1), throwOnErrorExit: false);
                result = commandResult;
                return commandResult.ExitCode == 0;
            });

        using FormCreateWorktree form = new(commands, module.WorkingDir);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        accessor.SetBranches([existing]);
        if (newBranch is not null)
        {
            accessor.SelectNewBranch(newBranch);
        }

        Dispatcher.UIThread.RunJobs();
        string path = Path.Combine(module.WorkingDir, directoryName);
        accessor.WorktreeDirectory.Text = path;
        Dispatcher.UIThread.RunJobs();

        accessor.Create.IsEnabled.Should().BeTrue();
        accessor.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        ExecutionResult completed = result ?? throw new AssertionException("The dialog did not run Git.");
        if (!shouldSucceed)
        {
            completed.ExitCode.Should().NotBe(0, "Git must reject the entire invalid branch name");
            completed.AllOutput.Should().Contain(newBranch!);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
            Directory.Exists(path).Should().BeFalse();
            module.GetRefs(RefsFilter.Heads).Should().NotContain(reference => reference.LocalName == "created");
            return;
        }

        completed.ExitCode.Should().Be(0, "Git should create the literal destination: {0}", completed.AllOutput);
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        Directory.Exists(path).Should().BeTrue();
        module.GetWorktrees().Single(worktree => Path.GetFullPath(worktree.Path) == Path.GetFullPath(path))
            .Branch.Should().Be(newBranch ?? "existing");
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void FormCreateWorktree_should_never_substitute_a_tag_for_the_selected_branch(bool branchDisappears, bool casingChanges)
    {
        using GitModuleTestHelper repository = new("worktree-selected-branch");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m original").Should().BeTrue();
        module.GitExecutable.RunCommand("branch topic").Should().BeTrue();
        IGitRef topic = module.GetRefs(RefsFilter.Heads).Single(reference => reference.Name == "topic");
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m tag-tip").Should().BeTrue();
        module.GitExecutable.RunCommand("tag --no-sign topic").Should().BeTrue();

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        commands.StartGitCommandProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<ArgumentString>())
            .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<ArgumentString>(1)));
        using FormCreateWorktree form = new(commands, module.WorkingDir);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        accessor.SetBranches([topic]);
        Dispatcher.UIThread.RunJobs();
        string target = Path.Combine(repository.TemporaryPath, "selected checkout");
        accessor.WorktreeDirectory.Text = target;
        Dispatcher.UIThread.RunJobs();
        accessor.Create.IsEnabled.Should().BeTrue();

        if (branchDisappears)
        {
            module.GitExecutable.RunCommand("branch --delete topic").Should().BeTrue();
            if (casingChanges)
            {
                module.GitExecutable.RunCommand($"branch TOPIC {topic.ObjectId}").Should().BeTrue();
                module.GetRefs(RefsFilter.Heads).Should().Contain(reference => reference.CompleteName == "refs/heads/TOPIC");
            }
        }

        WinFormsShims.IMessageBoxHost? previousHost;
        try
        {
            previousHost = WinFormsShims.ShimHost.MessageBoxHost;
        }
        catch (InvalidOperationException)
        {
            previousHost = null;
        }

        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            accessor.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            if (branchDisappears)
            {
                Directory.Exists(target).Should().BeFalse();
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
                commands.DidNotReceive().StartGitCommandProcessDialog(form, Arg.Any<ArgumentString>());
                messages.Received(1).Show(form, Arg.Is<string>(text => text.Contains("refs/heads/topic")), Arg.Any<string>(),
                    WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error, Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
            }
            else
            {
                Directory.Exists(target).Should().BeTrue();
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                GitWorktree checkout = module.GetWorktrees().Single(worktree => Path.GetFullPath(worktree.Path) == Path.GetFullPath(target));
                checkout.Branch.Should().Be("topic");
                checkout.Sha1.Should().Be(topic.ObjectId.ToString());
            }
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = previousHost!;
        }
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_use_the_normalized_automatic_directory_when_creating_a_branch()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AutoNormaliseBranchName.Value = true;
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m initial").Should().BeTrue();
        IGitBranchNameNormaliser normaliser = Substitute.For<IGitBranchNameNormaliser>();
        normaliser.Normalise("new branch", Arg.Any<GitBranchNameOptions>()).Returns("new-branch");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(normaliser);
        commands.StartGitCommandProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<ArgumentString>())
            .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<ArgumentString>(1)));

        string initialDirectory = Path.Combine(repository.TemporaryPath, "checkout");
        using FormCreateWorktree form = new(commands, initialDirectory);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        accessor.SetBranches([]);
        accessor.SelectNewBranch("new branch");
        Dispatcher.UIThread.RunJobs();

        accessor.WorktreeDirectory.Text.Should().Be(initialDirectory + "_new branch");
        accessor.Create.IsEnabled.Should().BeTrue();
        accessor.Create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        accessor.WorktreeDirectory.Text.Should().Be(initialDirectory + "_new-branch");
        Directory.Exists(initialDirectory + "_new-branch").Should().BeTrue();
        Directory.Exists(initialDirectory + "_new branch").Should().BeFalse();
        GitWorktree worktree = module.GetWorktrees().Single(worktree => worktree.Branch == "new-branch");
        Path.GetFullPath(worktree.Path).Should().Be(initialDirectory + "_new-branch");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task Worktree_creation_should_keep_the_confirmed_branch_through_a_modal(bool closeDuringProcess)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AutoNormaliseBranchName.Value = false;
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty --quiet -m initial").Should().BeTrue();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        string initialDirectory = Path.Combine(repository.TemporaryPath, "checkout");
        using FormCreateWorktree form = new(commands, initialDirectory);
        WorktreeDialogTestSupport.CreateAccessor accessor = form.GetTestAccessor();
        using TranslationTestScope translation = new("");
        using UpstreamTaskDialogObserver modal = new(dialog =>
        {
            if (!closeDuringProcess)
            {
                form.ClickControl(accessor.Create);
            }

            UpstreamTaskDialogObserver.Click(dialog, "OK");
            if (closeDuringProcess)
            {
                form.Close();
            }
        });
        commands.StartGitCommandProcessDialog(form, Arg.Any<ArgumentString>()).Returns(call =>
        {
            GitUI.Compat.TaskDialogPage confirmation = new() { Caption = "Create worktree" };
            confirmation.Buttons.Add(GitUI.Compat.TaskDialogButton.OK);
            GitUI.Compat.TaskDialog.ShowDialog(form, confirmation);
            return module.GitExecutable.RunCommand(call.ArgAt<ArgumentString>(1));
        });

        form.Show();
        try
        {
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            accessor.SetBranches([]);
            accessor.SelectNewBranch("confirmed");
            Dispatcher.UIThread.RunJobs();
            accessor.Create.IsEnabled.Should().BeTrue();
            form.ClickControl(accessor.Create);

            modal.Failure.Should().BeNull();
            modal.Count.Should().Be(1);
            commands.Received(1).StartGitCommandProcessDialog(form, Arg.Any<ArgumentString>());
            GitWorktree added = module.GetWorktrees().Skip(1).Should().ContainSingle().Subject;
            added.Branch.Should().Be("confirmed");
            Path.GetFullPath(added.Path).Should().Be(initialDirectory + "_confirmed");
            form.DialogResult.Should().Be(closeDuringProcess ? WinFormsShims.DialogResult.None : WinFormsShims.DialogResult.OK);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_build_the_original_relative_path_command()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetEffectiveSetting("worktree.useRelativePaths").Returns((string?)null);
        FormCreateWorktree form = new();

        ArgumentString command = form.GetTestAccessor().CreateCommand(module, "\"../repo_feature\"", "refs/heads/feature");

        command.ToString().Should().Contain("worktree add \"../repo_feature\" refs/heads/feature");
        command.ToString().Should().Contain("worktree.useRelativePaths=true");
    }

    [AvaloniaTest]
    public void FormCreateWorktree_should_use_the_existing_translation_keys_once()
    {
        FormCreateWorktree form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "$this", "Text", "Create a new worktree");
        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "btnCreateWorktree", "Text", "&Create the new worktree");
        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "gbxWhatToCheckout", "Text", "What to checkout:");
        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "lblNewWorktreeFolder", "Text", "New worktree &directory:");
        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "rbCheckoutExistingBranch", "Text", "Checkout an &existing branch:");
        translation.Received(1).AddTranslationItem(nameof(FormCreateWorktree), "rbCreateNewBranch", "Text", "Create a &new branch:\r\n(from current commit)");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormManageWorktree_should_apply_grid_rules_and_strike_out_only_deleted_rows(bool dark)
    {
        using FormManageWorktree form = new()
        {
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetWorktrees([
            new GitWorktree("main", GitWorktreeHeadType.Branch, "1111111", "trunk", IsDeleted: false),
            new GitWorktree("old", GitWorktreeHeadType.Branch, "2222222", "test", IsDeleted: true),
        ]);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        IBrush? rule = form.FindControl<Border>("Path")!.BorderBrush;
        rule.Should().NotBeNull();
        CheckRow(0, null);
        CheckRow(1, TextDecorations.Strikethrough);

        void CheckRow(int index, TextDecorationCollection? decorations)
        {
            ListBoxItem item = (ListBoxItem)accessor.Worktrees.ContainerFromIndex(index)!;
            ContentPresenter presenter = item.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
            presenter.BorderBrush.Should().BeSameAs(rule);
            Grid row = (Grid)presenter.Child!;
            row.Children.OfType<Border>().Should().HaveCount(3).And.OnlyContain(line => line.Background == rule);
            row.Children.OfType<TextBlock>().Should().HaveCount(4).And.OnlyContain(cell =>
                cell.Margin == new Thickness(3, 0) && cell.TextDecorations == decorations);

            string key = index == 0 ? "GitExtensionsDataGridViewSelectionBackgroundBrush" : "GitExtensionsWindowBackgroundBrush";
            item.TryFindResource(key, item.ActualThemeVariant, out object? background).Should().BeTrue();
            presenter.Background.Should().BeSameAs(background);
            form.MouseMove(item.TranslatePoint(new Point(16, item.Bounds.Height / 2), form)!.Value, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            item.IsPointerOver.Should().BeTrue();
            accessor.Worktrees.SelectedIndex.Should().Be(0);
            presenter.Background.Should().BeSameAs(background);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormManageWorktree_should_move_the_default_outline_without_changing_the_accept_button(bool dark)
    {
        using AppSettingsTestScope settings = new();
        GitWorktree main = new(Path.Combine(Path.GetTempPath(), "main"), GitWorktreeHeadType.Branch, "1111111", "main", IsDeleted: false);
        GitWorktree linked = new(Path.Combine(Path.GetTempPath(), "linked"), GitWorktreeHeadType.Branch, "2222222", "linked", IsDeleted: false);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(main.Path);
        module.GetWorktrees().Returns([main, linked]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormManageWorktree form = new(commands)
        {
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        accessor.txtWorktreeFilter.IsKeyboardFocusWithin.Should().BeTrue();
        accessor.Open.IsEnabled.Should().BeFalse();
        CheckBorders("NativeDisabledDefaultButtonBorder", "NativeButtonBorder");

        accessor.Create.Focus(NavigationMethod.Pointer).Should().BeTrue();
        CheckBorders("NativeButtonDisabledBorder", "NativeDefaultButtonBorder");
        accessor.Worktrees.SelectedItem = linked;
        accessor.Open.IsEnabled.Should().BeTrue();
        CheckBorders("NativeButtonBorder", "NativeDefaultButtonBorder");

        accessor.txtWorktreeFilter.Focus().Should().BeTrue();
        CheckBorders("NativeDefaultButtonBorder", "NativeButtonBorder");
        accessor.Create.Focus(NavigationMethod.Tab).Should().BeTrue();
        CheckBorders("NativeButtonBorder", "NativeDefaultButtonBorder");
        accessor.Open.Focus(NavigationMethod.Tab).Should().BeTrue();
        CheckBorders("NativeDefaultButtonBorder", "NativeButtonBorder");

        void CheckBorders(string open, string create)
        {
            form.AcceptButton.Should().BeSameAs(accessor.Open);
            accessor.Open.IsDefault.Should().BeTrue();
            accessor.Create.IsDefault.Should().BeFalse();
            CheckBorder(accessor.Open, open);
            CheckBorder(accessor.Create, create);
        }

        void CheckBorder(Button button, string role)
        {
            form.TryFindResource($"GitExtensions{role}Brush", form.ActualThemeVariant, out object? brush).Should().BeTrue();
            Border chrome = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
            chrome.BorderBrush.Should().BeSameAs(brush);

            Border inner = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonInnerBorder");
            if (role is "NativeDisabledDefaultButtonBorder" or "NativeDefaultButtonBorder")
            {
                form.TryFindResource("GitExtensionsNativeButtonInnerBorderBrush", form.ActualThemeVariant, out object? outline).Should().BeTrue();
                inner.BorderBrush.Should().BeSameAs(outline);
                if (dark)
                {
                    ((ISolidColorBrush)inner.BorderBrush!).Color.Should().Be(Color.FromRgb(160, 160, 160));
                    ((ISolidColorBrush)chrome.BorderBrush!).Color.Should().Be(button.IsEnabled ? Color.FromRgb(155, 155, 155) : Color.FromRgb(55, 55, 55));
                }
            }
            else
            {
                inner.BorderBrush.Should().BeNull();
            }
        }
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_size_the_fill_column_without_breaking_the_object_id_across_lines()
    {
        using FormManageWorktree form = new();
        string id = new('a', 40);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetWorktrees([new GitWorktree(new string('w', 84), GitWorktreeHeadType.Branch, id, "main", IsDeleted: false)]);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        form.ClientSize.Width.Should().Be(697);
        Border header = form.FindControl<Border>("Sha1")!;
        TextBlock sha = accessor.Worktrees.GetVisualDescendants().OfType<TextBlock>().Single(cell => cell.Text == id);
        header.Bounds.Width.Should().Be(90);
        sha.Bounds.Width.Should().BeLessThanOrEqualTo(header.Bounds.Width);
        double hiddenHeight = sha.Bounds.Height;
        ScrollViewer viewport = accessor.Worktrees.GetVisualAncestors().OfType<ScrollViewer>()
            .Single(viewer => viewer.Classes.Contains("gitextensions-data-grid-viewport"));
        viewport.Offset = new Vector(viewport.Extent.Width - viewport.Viewport.Width, 0);
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        sha.Bounds.Height.Should().Be(hiddenHeight);
        sha.MaxLines.Should().Be(1);
        sha.TextTrimming.Should().Be(TextTrimming.None);
        form.Width = 1500;
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();

        header.Bounds.Width.Should().BeGreaterThan(90);
        sha.Bounds.Width.Should().BeGreaterThan(90);
        sha.Bounds.Height.Should().Be(hiddenHeight);
    }

    [AvaloniaTest]
    public void ShowWorktrees_should_keep_the_last_all_cells_widths_only_while_the_filter_has_no_matches()
    {
        using AppSettingsTestScope settings = new();
        GitWorktree main = new("main", GitWorktreeHeadType.Branch, "1111111", "trunk", IsDeleted: false);
        GitWorktree linked = new("long-path-to-linked-checkout", GitWorktreeHeadType.Branch, "2222222", "feature/long-branch-name", IsDeleted: false);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(main.Path);
        module.GetWorktrees().Returns(Array.Empty<GitWorktree>());
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormManageWorktree form = new(commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        Border sha1 = form.FindControl<Border>("Sha1")!;
        Grid header = (Grid)sha1.Parent!;
        form.Show();
        double[] initial = ColumnWidths();
        initial.Should().OnlyContain(width => width > 0);

        accessor.SetWorktrees([main, linked], linked.Path);
        double[] populated = ColumnWidths();
        populated[0].Should().BeGreaterThan(initial[0]);
        populated[2].Should().BeGreaterThan(initial[2]);
        accessor.Open.IsEnabled.Should().BeTrue();

        accessor.txtWorktreeFilter.Text = "no-match+[]";
        ColumnWidths().Should().Equal(populated);
        accessor.Worktrees.Items.Should().BeEmpty();
        accessor.Open.IsEnabled.Should().BeFalse();
        accessor.Delete.IsEnabled.Should().BeFalse();

        double fill = sha1.Bounds.Width;
        form.Width += 200;
        ColumnWidths().Should().Equal(populated);
        sha1.Bounds.Width.Should().BeGreaterThan(fill);

        accessor.txtWorktreeFilter.Text = "trunk";
        double[] narrower = ColumnWidths();
        narrower[0].Should().BeLessThan(populated[0]);
        narrower[2].Should().BeLessThan(populated[2]);
        accessor.Worktrees.SelectedItem.Should().BeSameAs(main);

        accessor.txtWorktreeFilter.Text = "no match";
        ColumnWidths().Should().Equal(narrower);
        accessor.txtWorktreeFilter.Text = string.Empty;
        ColumnWidths().Should().Equal(populated);

        double[] ColumnWidths()
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            return [.. header.ColumnDefinitions.Take(3).Select(column => column.ActualWidth)];
        }
    }

    [AvaloniaTest]
    public void ShowWorktrees_should_filter_cached_paths_and_branches_and_protect_the_main_worktree()
    {
        using AppSettingsTestScope settings = new();
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        GitWorktree main = new(Path.Combine(root, "main"), GitWorktreeHeadType.Branch, "1111111", "trunk", IsDeleted: false);
        GitWorktree current = new(Path.Combine(root, "current"), GitWorktreeHeadType.Branch, "2222222", "feature/foo", IsDeleted: false);
        GitWorktree linked = new(Path.Combine(root, "test[1]"), GitWorktreeHeadType.Branch, "3333333", "feature/bar", IsDeleted: false);
        GitWorktree deleted = new(Path.Combine(root, "old"), GitWorktreeHeadType.Branch, "4444444", null, IsDeleted: true);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(current.Path);
        module.GetWorktrees().Returns([main, current, linked, deleted]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        using FormManageWorktree form = new(commands);
        form.Show();
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        Dispatcher.UIThread.RunJobs();
        accessor.txtWorktreeFilter.Text = string.Empty;
        accessor.lblWorktreeFilter.Target.Should().BeSameAs(accessor.txtWorktreeFilter);
        accessor.txtWorktreeFilter.IsKeyboardFocusWithin.Should().BeTrue();
        accessor.Worktrees.SelectedItem.Should().BeSameAs(current);

        accessor.Worktrees.SelectedItem = linked;
        accessor.txtWorktreeFilter.Text = "FEATURE/";
        accessor.Worktrees.Items.Should().Equal(current, linked);
        accessor.Worktrees.SelectedItem.Should().BeSameAs(linked);
        accessor.txtWorktreeFilter.Text = "TEST[1]";
        accessor.Worktrees.Items.Should().Equal(linked);
        accessor.Delete.IsEnabled.Should().BeTrue();
        accessor.Open.IsEnabled.Should().BeTrue();
        accessor.Prune.IsEnabled.Should().BeTrue();
        accessor.Delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        commands.Received(1).WorktreeDelete(form, linked.Path);

        accessor.txtWorktreeFilter.Text = "trunk";
        accessor.Worktrees.SelectedItem.Should().BeSameAs(main);
        accessor.Open.IsEnabled.Should().BeTrue();
        accessor.Delete.IsEnabled.Should().BeFalse();
        accessor.txtWorktreeFilter.Text = "no matches";
        accessor.Worktrees.Items.Should().BeEmpty();
        accessor.Worktrees.SelectedItem.Should().BeNull();
        accessor.Open.IsEnabled.Should().BeFalse();
        accessor.Delete.IsEnabled.Should().BeFalse();
        accessor.txtWorktreeFilter.Text = string.Empty;
        accessor.Worktrees.SelectedItem.Should().BeSameAs(current);
        accessor.Worktrees.Items.Should().Equal(main, current, linked, deleted);
        module.Received(1).GetWorktrees();
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_enable_actions_only_for_live_noncurrent_worktrees()
    {
        string root = Path.Combine(Path.GetTempPath(), $"gitextensions-worktrees-{Guid.NewGuid():N}");
        string mainPath = Path.Combine(root, "main");
        string linkedPath = Path.Combine(root, "feature");
        string deletedPath = Path.Combine(root, "deleted");
        IReadOnlyList<GitWorktree> worktrees =
        [
            new(mainPath, GitWorktreeHeadType.Branch, "1111111", "main", IsDeleted: false),
            new(linkedPath, GitWorktreeHeadType.Branch, "2222222", "feature", IsDeleted: false),
            new(deletedPath, GitWorktreeHeadType.Branch, "3333333", "old", IsDeleted: true),
        ];
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(mainPath);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormManageWorktree form = new(commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();

        accessor.SetWorktrees(worktrees);

        accessor.Open.IsEnabled.Should().BeFalse();
        accessor.Delete.IsEnabled.Should().BeFalse();
        accessor.Prune.IsEnabled.Should().BeTrue();

        accessor.Worktrees.SelectedItem = worktrees[1];
        accessor.Open.IsEnabled.Should().BeTrue();
        accessor.Delete.IsEnabled.Should().BeTrue();

        accessor.Worktrees.SelectedItem = worktrees[2];
        accessor.Open.IsEnabled.Should().BeFalse();
        accessor.Delete.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("Dialog")]
    [TestCase("File tree")]
    [TestCase("Command")]
    public void Worktree_actions_should_protect_the_active_linked_checkout_reached_by_another_path(string surface)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        string linked = CreateLinkedWorktree(repository);
        string alias = Path.Combine(repository.TemporaryPath, "alias");
        if (OperatingSystem.IsWindows())
        {
            // The copied gitfile represents the same administration directory without requiring symlink privileges in CI.
            Directory.CreateDirectory(alias);
            File.Copy(Path.Combine(linked, ".git"), Path.Combine(alias, ".git"));
        }
        else
        {
            Directory.CreateSymbolicLink(alias, linked);
        }

        GitModule current = new(new GitExecutorProvider(new GitDirectoryResolver()), alias);
        current.IsValidGitWorkingDir().Should().BeTrue();
        current.WorkingDir.Should().NotBe(linked);
        GitUICommands commands = new(GitUICommands.EmptyServiceProvider, current);
        using FormManageWorktree form = new(commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        try
        {
            form.Show();
            accessor.Worktrees.SelectedItem = accessor.Worktrees.Items.Cast<GitWorktree>()
                .Single(worktree => worktree.Branch == "linked");
            if (surface == "File tree")
            {
                AssertFileTreeProtectsCurrentCheckout(current);
            }
            else if (surface == "Command")
            {
                using UpstreamTaskDialogObserver dialogs = new(window => UpstreamTaskDialogObserver.Click(window, "No"));
                commands.WorktreeDelete(form, linked).Should().BeFalse();
                dialogs.Failure.Should().BeNull();
                dialogs.Count.Should().Be(0);
                Directory.Exists(linked).Should().BeTrue();
            }
            else
            {
                accessor.Delete.IsEnabled.Should().BeFalse();
                accessor.Open.IsEnabled.Should().BeFalse();
            }
        }
        finally
        {
            form.Close();
            if (!OperatingSystem.IsWindows())
            {
                Directory.Delete(alias);
            }
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("confirmed")]
    [TestCase("replaced")]
    [TestCase("closed")]
    public void WorktreeDelete_should_recheck_the_linked_checkout_after_confirmation(string change)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        string linked = CreateLinkedWorktree(repository);
        string protectedFile = Path.Combine(linked, "unrelated.txt");
        GitUICommands commands = new(GitUICommands.EmptyServiceProvider, repository.Module);
        using FormManageWorktree form = new(commands);
        List<string?> dialogText = [];
        using UpstreamTaskDialogObserver dialogs = new(window =>
        {
            dialogText.AddRange(window.GetVisualDescendants().OfType<SelectableTextBlock>().Select(control => control.Text));
            bool isConfirmation = window.GetVisualDescendants().OfType<Button>()
                .Any(button => button.Content is AccessText { Text: "Yes" });
            if (!isConfirmation)
            {
                window.Close();
                return;
            }

            if (change == "replaced")
            {
                Directory.Move(linked, Path.Combine(repository.TemporaryPath, "moved-checkout"));
                Directory.CreateDirectory(linked);
                File.WriteAllText(protectedFile, "unrelated content");
            }

            UpstreamTaskDialogObserver.Click(window, "Yes");
            if (change == "closed")
            {
                form.Close();
            }
        });

        try
        {
            form.Show();
            bool removed = commands.WorktreeDelete(form, linked);
            dialogs.Failure.Should().BeNull();
            if (change == "replaced")
            {
                File.ReadAllText(protectedFile).Should().Be("unrelated content");
            }

            removed.Should().Be(change == "confirmed");
            if (change == "replaced")
            {
                dialogs.Count.Should().Be(2);
                dialogText.Should().Contain(text => text != null && text.Contains(linked) && text.Contains("failed", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                Directory.Exists(linked).Should().Be(change == "closed");
                dialogs.Count.Should().Be(1);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void WorktreeSwitch_should_ignore_confirmation_after_the_requesting_window_closes()
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        using GitModuleTestHelper repository = new(nameof(WorktreeDialogTests));
        AppSettings.DontConfirmSwitchWorktree.Value = false;
        string linked = CreateLinkedWorktree(repository);
        GitUICommands commands = new(GitUICommands.EmptyServiceProvider, repository.Module);
        using FormManageWorktree form = new(commands);
        using UpstreamTaskDialogObserver dialogs = new(window =>
        {
            UpstreamTaskDialogObserver.Click(window, "Yes");
            form.Close();
        });

        form.Show();
        try
        {
            commands.WorktreeSwitch(form, linked).Should().BeFalse();
            dialogs.Failure.Should().BeNull();
            dialogs.Count.Should().Be(1);
            Directory.Exists(linked).Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    private static void AssertFileTreeProtectsCurrentCheckout(GitModule module)
    {
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        IGitUICommands treeCommands = Substitute.For<IGitUICommands>();
        treeCommands.Module.Returns(module);
        IHotkeySettingsLoader hotkeys = Substitute.For<IHotkeySettingsLoader>();
        treeCommands.GetService(typeof(IHotkeySettingsLoader)).Returns(hotkeys);
        IGitUICommandsSource source = Substitute.For<IGitUICommandsSource>();
        source.UICommands.Returns(treeCommands);
        using RepoObjectsTree control = RepoObjectsTreeTestExtensions.Create(source);
        Window window = new() { Width = 360, Height = 560, Content = control };
        try
        {
            window.Show();
            control.RefreshFromModule(module.GetRefs);
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            TreeViewItem root = accessor.TreeView.Items.Cast<TreeViewItem>().Single(item => item.Tag is WorktreeTree);
            TreeViewItem selected = root.Items.Cast<TreeViewItem>()
                .Single(item => item.Tag is WorktreeNode node && node.Worktree.Branch == "linked");
            ((WorktreeNode)selected.Tag!).IsCurrent.Should().BeTrue();
            accessor.SelectNode<WorktreeNode>([HeaderText(root), HeaderText(selected)]);
            accessor.OpenContextMenu();
            control.mnubtnOpenWorktree.IsVisible.Should().BeTrue();
            control.mnubtnOpenWorktree.IsEnabled.Should().BeFalse();
            control.mnubtnDeleteWorktree.IsEnabled.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    private static string HeaderText(TreeViewItem item) => ((TextBlock)((StackPanel)item.Header!).Children[1]).Text!;

    private static string CreateLinkedWorktree(GitModuleTestHelper repository)
    {
        repository.Module.GitExecutable.RunCommand("commit --allow-empty --quiet -m initial").Should().BeTrue();
        string linked = Path.Combine(repository.TemporaryPath, "linked");
        repository.Module.GitExecutable.RunCommand(new GitArgumentBuilder("worktree") { "add", "--quiet", "-b", "linked", linked.Quote() })
            .Should().BeTrue();
        return linked;
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void FormManageWorktree_should_use_the_configured_monospace_font_for_commit_ids()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MonospaceFont = new WinFormsShims.Font(
            "Courier New",
            20,
            WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
        string mainPath = Path.Combine(Path.GetTempPath(), $"gitextensions-worktrees-{Guid.NewGuid():N}");
        GitWorktree main = new(mainPath, GitWorktreeHeadType.Branch, "1111111", "main", IsDeleted: false);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(mainPath);
        module.GetWorktrees().Returns([main]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormManageWorktree form = new(commands);
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            ListBox worktrees = form.FindControl<ListBox>("Worktrees")!;
            form.GetTestAccessor().txtWorktreeFilter.IsKeyboardFocusWithin.Should().BeTrue();
            Grid footer = form.FindControl<Grid>("ControlsPanel")!;
            ((DockPanel)footer.Parent!).Background.Should().BeSameAs(footer.Background);
            TextBlock id = worktrees.GetVisualDescendants().OfType<TextBlock>()
                .Single(block => block.Text == main.Sha1);

            id.FontFamily.Name.Should().Be(BundledFontTests.ExpectedMonospace("Courier New"));
            id.FontSize.Should().BeApproximately(20 * 96d / 72d, 0.001d);
            id.FontStyle.Should().Be(FontStyle.Italic);
            id.FontWeight.Should().Be(FontWeight.Bold);
            id.TextWrapping.Should().Be(TextWrapping.Wrap);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_forward_selected_and_create_actions()
    {
        string root = Path.Combine(Path.GetTempPath(), $"gitextensions-worktrees-{Guid.NewGuid():N}");
        GitWorktree main = new(Path.Combine(root, "main"), GitWorktreeHeadType.Branch, "1111111", "main", IsDeleted: false);
        GitWorktree linked = new(Path.Combine(root, "feature"), GitWorktreeHeadType.Branch, "2222222", "feature", IsDeleted: false);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(main.Path);
        module.GetWorktrees().Returns([main, linked]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.WorktreeCreate(Arg.Any<GitExtensions.Shims.WinForms.IWin32Window>(), main.Path).Returns(true);
        FormManageWorktree form = new(commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        accessor.SetWorktrees([main, linked], linked.Path);

        accessor.Open.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        accessor.Delete.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        accessor.Create.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        commands.Received(1).WorktreeSwitch(form, linked.Path);
        commands.Received(1).WorktreeDelete(form, linked.Path);
        commands.Received(1).WorktreeCreate(form, main.Path);
        form.ShouldRefreshRevisionGrid.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_open_a_worktree_only_on_a_row_double_click()
    {
        string root = Path.Combine(Path.GetTempPath(), $"gitextensions-worktrees-{Guid.NewGuid():N}");
        GitWorktree main = new(Path.Combine(root, "main"), GitWorktreeHeadType.Branch, "1111111", "main", IsDeleted: false);
        GitWorktree linked = new(Path.Combine(root, "feature"), GitWorktreeHeadType.Branch, "2222222", "feature", IsDeleted: false);
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(main.Path);
        module.GetWorktrees().Returns([main, linked]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormManageWorktree form = new(commands);
        form.Show();
        try
        {
            ListBox worktrees = form.FindControl<ListBox>("Worktrees")!;
            worktrees.SelectedItem = linked;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Point blank = worktrees.TranslatePoint(new Point(16, worktrees.Bounds.Height - 12), form)!.Value;
            int doubleTaps = 0;
            worktrees.AddHandler(InputElement.DoubleTappedEvent, (_, _) => doubleTaps++,
                RoutingStrategies.Bubble, handledEventsToo: true);

            DoubleClick(blank);

            doubleTaps.Should().Be(1, "the blank area is part of the native worktree list");
            commands.DidNotReceive().WorktreeSwitch(form, linked.Path);
            ListBoxItem row = worktrees.GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => ReferenceEquals(item.Content, linked));
            Point cell = row.TranslatePoint(new Point(16, row.Bounds.Height / 2), form)!.Value;

            DoubleClick(cell);

            doubleTaps.Should().Be(2);
            commands.Received(1).WorktreeSwitch(form, linked.Path);
        }
        finally
        {
            form.Close();
        }

        void DoubleClick(Point point)
        {
            form.MouseMove(point, Avalonia.Input.RawInputModifiers.None);
            for (int click = 0; click < 2; click++)
            {
                form.MouseDown(point, MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
                form.MouseUp(point, MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
            }
        }
    }

    [AvaloniaTest]
    public void WorktreesOnCellDoubleClick_should_open_the_selection_from_a_column_header_once()
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out IGitUICommands commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        accessor.txtWorktreeFilter.Text = "linked";
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();
        Border header = form.FindControl<Border>("Branch")!;
        form.ClickControl(header);
        form.ClickControl(header);
        commands.Received(1).WorktreeSwitch(form, "linked");
        form.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false, RawInputModifiers.None)]
    [TestCase(false, RawInputModifiers.Shift)]
    [TestCase(false, RawInputModifiers.Control)]
    [TestCase(true, RawInputModifiers.None)]
    public void Worktrees_KeyDown_should_open_once_before_Enter_moves_the_current_cell(bool accepted, RawInputModifiers modifiers)
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out IGitUICommands commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        commands.WorktreeSwitch(form, "linked").Returns(accepted);
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        accessor.Worktrees.IsKeyboardFocusWithin.Should().BeTrue();
        form.PressKey(Key.Enter, PhysicalKey.Enter);
        commands.DidNotReceiveWithAnyArgs().WorktreeSwitch(default, default!);
        accessor.Worktrees.SelectedIndex.Should().Be(1);
        form.PressKey(Key.Enter, PhysicalKey.Enter, modifiers);
        commands.Received(1).WorktreeSwitch(form, "linked");
        commands.DidNotReceive().WorktreeSwitch(form, "detached");
        form.IsVisible.Should().Be(!accepted);
        if (!accepted)
        {
            accessor.Worktrees.SelectedIndex.Should().Be(modifiers == RawInputModifiers.Control ? 1 : 2);
            accessor.Worktrees.IsKeyboardFocusWithin.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_route_filter_Enter_the_label_mnemonic_and_Escape()
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        using FormManageWorktree form = ShowManager(out IGitUICommands commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        ControlAutomationPeer.CreatePeerForElement(accessor.txtWorktreeFilter)!.GetName().Should().Be("Filter worktrees:");
        AutomationProperties.GetAccessKey(accessor.txtWorktreeFilter).Should().Be("Alt+I");
        form.KeyTextInput("LINKED");
        accessor.Worktrees.Items.Should().HaveCount(1);
        form.PressKey(Key.Enter, PhysicalKey.Enter);
        commands.Received(1).WorktreeSwitch(form, "linked");
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        accessor.Worktrees.IsKeyboardFocusWithin.Should().BeTrue();
        form.PressKey(Key.I, PhysicalKey.I, RawInputModifiers.Alt, symbol: "i");
        accessor.txtWorktreeFilter.IsKeyboardFocusWithin.Should().BeTrue();
        form.PressKey(Key.Escape, PhysicalKey.Escape);
        form.IsVisible.Should().BeFalse();
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_traverse_cells_and_the_source_button_order()
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out _);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        ListBox grid = accessor.Worktrees;
        TabTo(grid);
        for (int column = 1; column < 4; column++)
        {
            TabTo(grid);
            grid.SelectedIndex.Should().Be(0);
        }

        TabTo(grid);
        grid.SelectedIndex.Should().Be(1);
        TabTo(grid, RawInputModifiers.Shift);
        grid.SelectedIndex.Should().Be(0);
        form.PressKey(Key.End, PhysicalKey.End, RawInputModifiers.Control);
        grid.SelectedIndex.Should().Be(2);
        TabTo(accessor.Open);
        TabTo(accessor.Delete);
        TabTo(accessor.Create);
        TabTo(accessor.Prune);
        TabTo(accessor.txtWorktreeFilter);
        TabTo(grid);
        form.PressKey(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
        grid.SelectedIndex.Should().Be(0);
        TabTo(accessor.txtWorktreeFilter, RawInputModifiers.Shift);
        TabTo(grid);
        TabTo(accessor.Create, RawInputModifiers.Control);
        return;

        void TabTo(Control control, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            form.PressKey(Key.Tab, PhysicalKey.Tab, modifiers);
            control.IsKeyboardFocusWithin.Should().BeTrue("Tab should reach {0}, focus was {1}", control.Name, form.FocusManager?.GetFocusedElement());
        }
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_track_a_pointer_cell_and_return_to_the_first_column_after_filtering()
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out _);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        ListBox grid = accessor.Worktrees;
        TextBlock linkedBranch = grid.GetVisualDescendants().OfType<TextBlock>().Single(cell => cell.Text == "topic");
        form.ClickControl(linkedBranch);
        grid.SelectedIndex.Should().Be(1);
        form.PressKey(Key.Right, PhysicalKey.ArrowRight);
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        grid.SelectedIndex.Should().Be(2);
        form.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        grid.SelectedIndex.Should().Be(1);
        accessor.txtWorktreeFilter.Focus().Should().BeTrue();
        form.KeyTextInput("topic");
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        grid.IsKeyboardFocusWithin.Should().BeTrue();
        form.PressKey(Key.Home, PhysicalKey.Home);
        form.PressKey(Key.Tab, PhysicalKey.Tab, RawInputModifiers.Shift);
        accessor.txtWorktreeFilter.IsKeyboardFocusWithin.Should().BeTrue();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(Key.C, PhysicalKey.C, RawInputModifiers.Control)]
    [TestCase(Key.C, PhysicalKey.C, RawInputModifiers.Control | RawInputModifiers.Shift)]
    [TestCase(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Control)]
    public async Task FormManageWorktree_should_copy_the_full_selected_row_without_headers(Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out _);
        using IDisposable clipboard = DialogTestSupport.UseNativeClipboard(form);
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        form.PressKey(Key.Down, PhysicalKey.ArrowDown);
        form.PressKey(key, physical, modifiers);
        (await form.Clipboard!.TryGetTextAsync()).Should().Be("linked\tBranch\ttopic\t2222222");
        form.PressKey(Key.Down, PhysicalKey.ArrowDown);
        form.PressKey(key, physical, modifiers);
        (await form.Clipboard!.TryGetTextAsync()).Should().Be("detached\tDetached\t\t3333333");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormManageWorktree_should_reload_after_prune_and_only_after_accepted_create_or_delete(bool accepted)
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out IGitUICommands commands);
        FormManageWorktree.TestAccessor accessor = form.GetTestAccessor();
        IGitModule module = commands.Module;
        GitWorktree main = (GitWorktree)accessor.Worktrees.Items[0]!;
        GitWorktree linked = (GitWorktree)accessor.Worktrees.Items[1]!;
        commands.WorktreeCreate(form, main.Path).Returns(accepted);
        commands.WorktreeDelete(form, linked.Path).Returns(accepted);
        commands.StartCommandLineProcessDialog(form, null, "worktree prune").Returns(accepted);
        module.GetWorktrees().Returns([main, linked]);
        accessor.txtWorktreeFilter.Text = "topic";
        accessor.Prune.IsEnabled.Should().BeTrue();
        form.ClickControl(accessor.Prune);
        commands.Received(1).StartCommandLineProcessDialog(form, null, "worktree prune");
        accessor.Prune.IsEnabled.Should().BeFalse();
        accessor.Worktrees.Items.Should().Equal(linked);
        module.GetWorktrees().Returns([main]);
        form.ClickControl(accessor.Delete);
        commands.Received(1).WorktreeDelete(form, linked.Path);
        accessor.Worktrees.ItemCount.Should().Be(accepted ? 0 : 1);
        form.ShouldRefreshRevisionGrid.Should().BeFalse();
        module.GetWorktrees().Returns([main, linked]);
        form.ClickControl(accessor.Create);
        commands.Received(1).WorktreeCreate(form, main.Path);
        form.ShouldRefreshRevisionGrid.Should().Be(accepted);
        accessor.Worktrees.Items.Should().Equal(linked);
        module.Received(accepted ? 4 : 2).GetWorktrees();
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task FormManageWorktree_should_offer_a_selected_row_as_text_csv_and_html()
    {
        using AppSettingsTestScope settings = new();
        using FormManageWorktree form = ShowManager(out IGitUICommands commands);
        GitWorktree linked = new("č &  dir,1", GitWorktreeHeadType.Branch, "4444444", "q\"uote", IsDeleted: false);
        ListBox grid = form.GetTestAccessor().Worktrees;
        commands.Module.GetWorktrees().Returns([(GitWorktree)grid.Items[0]!, linked]);
        form.ClickControl(form.GetTestAccessor().Prune);
        form.GetTestAccessor().txtWorktreeFilter.Focus();
        form.PressKey(Key.Tab, PhysicalKey.Tab);
        form.PressKey(Key.Down, PhysicalKey.ArrowDown);
        form.PressKey(Key.C, PhysicalKey.C, RawInputModifiers.Control);

        Avalonia.Input.Platform.IClipboard clipboard = form.Clipboard!;
        (await clipboard.TryGetTextAsync()).Should().Be("č &  dir,1\tBranch\tq\"uote\t4444444");
        (await GetFormatAsync(ClipboardTable.CsvIdentifier)).Should().Be("\"č &  dir,1\",Branch,\"q\"\"uote\",4444444");
        const string Fragment = "<TABLE><TR><TD>č &amp; &nbsp;dir,1</TD><TD>Branch</TD><TD>q&quot;uote</TD><TD>4444444</TD></TR></TABLE>";
        string html = await GetFormatAsync(ClipboardHtml.Data.Identifier);
        if (ClipboardHtml.Data.Format == ClipboardHtmlFormat.WindowsHeader)
        {
            string[] lines = html.Split("\r\n");
            int[] offsets = lines.Skip(1).Take(4).Select(line => int.Parse(line.Split(':')[1], CultureInfo.InvariantCulture)).ToArray();
            byte[] bytes = Encoding.UTF8.GetBytes(html);
            Encoding.UTF8.GetString(bytes[offsets[0]..offsets[1]]).Should().StartWith("<HTML>").And.EndWith("</HTML>");
            Encoding.UTF8.GetString(bytes[offsets[2]..offsets[3]]).Should().Be(Fragment);
        }
        else
        {
            html.Should().Be(Fragment);
        }

        async Task<string> GetFormatAsync(string identifier)
            => ClipboardHtml.Data.Format == ClipboardHtmlFormat.Text
                ? (await clipboard.TryGetValueAsync(DataFormat.CreateStringPlatformFormat(identifier)))!
                : Encoding.UTF8.GetString((await clipboard.TryGetValueAsync(DataFormat.CreateBytesPlatformFormat(identifier)))!);
    }

    private static FormManageWorktree ShowManager(out IGitUICommands commands)
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns("main");
        module.GetWorktrees().Returns([
            new GitWorktree("main", GitWorktreeHeadType.Branch, "1111111", "trunk", IsDeleted: false),
            new GitWorktree("linked", GitWorktreeHeadType.Branch, "2222222", "topic", IsDeleted: false),
            new GitWorktree("detached", GitWorktreeHeadType.Detached, "3333333", null, IsDeleted: false) { IsPrunable = true },
        ]);
        commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormManageWorktree form = new(commands);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        form.UpdateLayout();
        return form;
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_compare_paths_with_host_semantics()
    {
        string path = Path.Combine(Path.GetTempPath(), "GitExtensions", "Worktree");
        string pathWithTrailingSeparator = path + Path.DirectorySeparatorChar;

        WorktreePath.AreEqual(path, pathWithTrailingSeparator).Should().BeTrue();
        WorktreePath.AreEqual(path, path.ToUpperInvariant()).Should().Be(OperatingSystem.IsWindows());
    }

    [AvaloniaTest]
    public void WorktreeSwitch_should_accept_an_existing_directory_without_a_browse_owner()
    {
        string worktreePath = Path.Combine(Path.GetTempPath(), $"gitextensions-switch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(worktreePath);
        bool oldConfirmation = AppSettings.DontConfirmSwitchWorktree.Value;
        try
        {
            AppSettings.DontConfirmSwitchWorktree.Value = true;
            GitUICommands commands = new(Substitute.For<IServiceProvider>(), Substitute.For<IGitModule>());

            commands.WorktreeSwitch(owner: null, worktreePath).Should().BeTrue();
            commands.WorktreeSwitch(owner: null, Path.Combine(worktreePath, "missing")).Should().BeFalse();
        }
        finally
        {
            AppSettings.DontConfirmSwitchWorktree.Value = oldConfirmation;
            Directory.Delete(worktreePath);
        }
    }

    [AvaloniaTest]
    public void FormManageWorktree_should_use_the_existing_translation_keys_once()
    {
        FormManageWorktree form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "$this", "Text", "Existing worktrees");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "lblWorktreeFilter", "Text", "F&ilter worktrees:");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "Path", "HeaderText", "Path");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "Type", "HeaderText", "Type");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "Branch", "HeaderText", "Branch");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "Sha1", "HeaderText", "SHA-1");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "buttonCreateNewWorktree", "Text", "&Create...");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "buttonDeleteSelectedWorktree", "Text", "&Delete selected");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "buttonOpenSelectedWorktree", "Text", "&Open selected");
        translation.Received(1).AddTranslationItem(nameof(FormManageWorktree), "buttonPruneWorktrees", "Text", "&Prune deleted worktrees");
    }

    private static IGitRef CreateBranch(string name)
    {
        IGitRef branch = Substitute.For<IGitRef>();
        branch.Name.Returns(name);
        branch.LocalName.Returns(name);
        return branch;
    }
}
