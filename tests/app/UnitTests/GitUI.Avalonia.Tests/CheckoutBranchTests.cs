using System.ComponentModel.Design;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CheckoutBranchTests
{
    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void Branches_should_show_a_validation_error_on_focus_loss_and_clear_it_on_edit()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.IsDirtyDir().Returns(true);
        using TranslationTestScope translationScope = new("");
        using FormCheckoutBranch form = new(commands, branch: "feature", remote: false);
        try
        {
            form.Show();
            form.UpdateLayout();
            ComboBox branches = form.FindControl<ComboBox>("Branches")!;
            TextBox editor = branches.GetVisualDescendants().OfType<TextBox>()
                .Single(textBox => textBox.Name == "PART_EditableTextBox");
            editor.Focus().Should().BeTrue();
            editor.Text = "absent-branch";
            Dispatcher.UIThread.RunJobs();

            RadioButton merge = form.FindControl<RadioButton>("rbMerge")!;
            merge.Focus();
            Dispatcher.UIThread.RunJobs();

            editor.IsFocused.Should().BeTrue();
            branches.GetValue(DataValidationErrors.HasErrorsProperty).Should().BeTrue();
            branches.GetValue(DataValidationErrors.ErrorsProperty).Should()
                .Contain(error => error.ToString() == "An existing branch must be selected.");

            editor.Text = "another-branch";
            Dispatcher.UIThread.RunJobs();
            branches.GetValue(DataValidationErrors.HasErrorsProperty).Should().BeFalse();

            form.FindControl<RadioButton>("Remotebranch")!.Focus().Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCheckoutBranch_should_populate_local_branches_and_collapse_remote_options()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");

        FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);

        ComboBox branches = form.FindControl<ComboBox>("Branches")
            ?? throw new InvalidOperationException("Branch selector was not created.");
        Control remoteBranch = form.FindControl<Control>("Remotebranch")
            ?? throw new InvalidOperationException("Remote branch selector was not created.");
        Control remoteOptions = form.FindControl<Control>("tlpnlRemoteOptions")
            ?? throw new InvalidOperationException("Remote options were not created.");

        branches.ItemsSource!.Cast<string>().Should().BeEquivalentTo(
            new[] { "feature", "main" },
            options => options.WithStrictOrdering());
        remoteBranch.IsVisible.Should().BeTrue("checking out a remote branch is offered");
        remoteOptions.IsVisible.Should().BeFalse("the remote options only apply to a remote branch");
    }

    [AvaloniaTest]
    public void Switching_to_remote_branches_should_populate_them_and_show_the_remote_options()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");

        FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        ComboBox branches = form.FindControl<ComboBox>("Branches")!;
        RadioButton remoteBranch = form.FindControl<RadioButton>("Remotebranch")!;
        Control remoteOptions = form.FindControl<Control>("tlpnlRemoteOptions")!;
        RadioButton resetBranch = form.FindControl<RadioButton>("rbResetBranch")!;
        TextBox customBranchName = form.FindControl<TextBox>("txtCustomBranchName")!;

        remoteBranch.IsChecked = true;

        remoteOptions.IsVisible.Should().BeTrue();
        branches.ItemsSource!.Cast<string>().Should().BeEquivalentTo(
            new[] { "origin/feature", "origin/main" },
            options => options.WithStrictOrdering());

        branches.SelectedItem = "origin/feature";

        customBranchName.Text.Should().Be("origin_feature", "the suggested name combines remote and branch");
        resetBranch.Content.Should().Be(
            "Cr_eate local branch with same name:",
            "no local tracking branch exists, so reset becomes create");
    }

    [AvaloniaTest]
    public void OkClick_should_run_checkout_for_the_selected_local_branch()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        TestScriptEventRecorder scriptEvents = (TestScriptEventRecorder)commands.GetRequiredService<IScriptsRunner>();
        module.IsDirtyDir().Returns(true);
        IGitCommand? checkoutCommand = null;
        commands.StartCommandLineProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Do<IGitCommand>(command => checkoutCommand = command))
            .Returns(true);

        FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        form.Show();
        try
        {
            ComboBox branches = form.FindControl<ComboBox>("Branches")
                ?? throw new InvalidOperationException("Branch selector was not created.");
            Button ok = form.FindControl<Button>("Ok")
                ?? throw new InvalidOperationException("Checkout button was not created.");
            RadioButton merge = form.FindControl<RadioButton>("rbMerge")
                ?? throw new InvalidOperationException("Merge-local-changes option was not created.");

            branches.SelectedItem = "feature";
            merge.IsChecked = true;
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            checkoutCommand.Should().NotBeNull();
            checkoutCommand!.ChangesRepoState.Should().BeTrue();
            checkoutCommand.Arguments.ToString().Should().Be("checkout --merge \"feature\"");
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeCheckout, ScriptEvent.AfterCheckout);
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            module.Received().GetRefs(RefsFilter.Heads);
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void OkClick_should_checkout_a_remote_branch_tracking_a_new_custom_branch()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        IGitCommand? checkoutCommand = null;
        commands.StartCommandLineProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Do<IGitCommand>(command => checkoutCommand = command))
            .Returns(true);

        FormCheckoutBranch form = new(commands, branch: "origin/feature", remote: true);
        form.Show();
        try
        {
            RadioButton createWithCustomName = form.FindControl<RadioButton>("rbCreateBranchWithCustomName")!;
            TextBox customBranchName = form.FindControl<TextBox>("txtCustomBranchName")!;
            Button ok = form.FindControl<Button>("Ok")!;

            createWithCustomName.IsChecked = true;
            customBranchName.Text.Should().Be("origin_feature");
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            checkoutCommand.Should().NotBeNull();
            checkoutCommand!.Arguments.ToString().Should().Be("checkout -b \"origin_feature\" --track \"refs/remotes/origin/feature\"");
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void OkClick_should_checkout_a_remote_branch_in_detached_head()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        IGitCommand? checkoutCommand = null;
        commands.StartCommandLineProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Do<IGitCommand>(command => checkoutCommand = command))
            .Returns(true);

        FormCheckoutBranch form = new(commands, branch: "origin/feature", remote: true);
        form.Show();
        try
        {
            RadioButton dontCreate = form.FindControl<RadioButton>("rbDontCreate")!;
            Button ok = form.FindControl<Button>("Ok")!;

            dontCreate.IsChecked = true;
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            checkoutCommand.Should().NotBeNull();
            checkoutCommand!.Arguments.ToString().Should().Be("checkout \"refs/remotes/origin/feature\"");
            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void OkClick_should_stash_before_checkout_and_pop_afterwards()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.IsDirtyDir().Returns(true);
        ConfigureAutoStash(commands, module);
        commands.StartCommandLineProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<IGitCommand>()).Returns(true);

        bool? original = AppSettings.AutoPopStashAfterCheckoutBranch;
        try
        {
            // Answer the "apply stashed items again?" question without showing it.
            AppSettings.AutoPopStashAfterCheckoutBranch = true;

            FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
            form.Show();
            try
            {
                ComboBox branches = form.FindControl<ComboBox>("Branches")!;
                RadioButton stash = form.FindControl<RadioButton>("rbStash")!;
                Button ok = form.FindControl<Button>("Ok")!;

                stash.IsVisible.Should().BeTrue("stashing local changes is offered again");

                branches.SelectedItem = "feature";
                stash.IsChecked = true;
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                commands.Received(1).StashSave(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
                commands.Received(1).StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>());
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
        }
        finally
        {
            AppSettings.AutoPopStashAfterCheckoutBranch = original;
        }
    }

    [AvaloniaTest]
    [TestCase("cancel")]
    [TestCase("Yes")]
    [TestCase("No")]
    public void OkClick_should_remember_only_an_actual_verified_auto_pop_stash_answer(string answer)
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.IsDirtyDir().Returns(true);
        ConfigureAutoStash(commands, module);
        commands.StartCommandLineProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<IGitCommand>()).Returns(true);
        bool? original = AppSettings.AutoPopStashAfterCheckoutBranch;
        AppSettings.AutoPopStashAfterCheckoutBranch = null;
        FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        try
        {
            using UpstreamTaskDialogObserver observer = new(window =>
            {
                window.GetVisualDescendants().OfType<CheckBox>().Single().IsChecked = true;
                if (answer == "cancel")
                {
                    window.Close();
                }
                else
                {
                    UpstreamTaskDialogObserver.Click(window, answer);
                }
            });
            form.Show();
            form.FindControl<ComboBox>("Branches")!.SelectedItem = "feature";
            form.FindControl<RadioButton>("rbStash")!.IsChecked = true;
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            observer.Count.Should().Be(1);
            observer.Failure.Should().BeNull();
            AppSettings.AutoPopStashAfterCheckoutBranch.Should().Be(answer == "cancel" ? null : answer == "Yes");
            if (answer == "Yes")
            {
                commands.Received(1).StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>());
            }
            else
            {
                commands.DidNotReceive().StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>());
            }
        }
        finally
        {
            form.Close();
            AppSettings.AutoPopStashAfterCheckoutBranch = original;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void OkClick_should_only_restore_the_stash_created_by_that_checkout(bool createsStash)
    {
        using AppSettingsTestScope settings = new();
        using TranslationTestScope translation = new("");
        AppSettings.AutoPopStashAfterCheckoutBranch = null;
        using GitModuleTestHelper repository = new("checkout-autostash");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("symbolic-ref HEAD refs/heads/main").Should().BeTrue();
        string file = Path.Join(module.WorkingDir, "tracked.txt");
        File.WriteAllText(file, "baseline\n");
        module.GitExecutable.RunCommand("add -- tracked.txt").Should().BeTrue();
        module.GitExecutable.RunCommand("commit -m initial").Should().BeTrue();
        module.GitExecutable.RunCommand("branch feature").Should().BeTrue();
        ObjectId original = PushStash("older stash");
        File.WriteAllText(file, "changes from checkout\n");

        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        commands.Module.Returns(module);
        commands.StartCommandLineProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<IGitCommand>())
            .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<IGitCommand>(1).Arguments));
        commands.StashSave(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(call =>
            {
                if (!createsStash)
                {
                    module.GitExecutable.RunCommand("restore -- tracked.txt").Should().BeTrue();
                }

                return module.GitExecutable.RunCommand(
                    Commands.StashSave(call.ArgAt<bool>(1), call.ArgAt<bool>(2), call.ArgAt<string>(3), call.ArgAt<IReadOnlyList<string>?>(4)));
            });
        commands.StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>()).Returns(
            call => module.GitExecutable.RunCommand($"stash pop {call.ArgAt<string>(1).QuoteNE()}"));

        ObjectId newer = default;
        using UpstreamTaskDialogObserver observer = new(window =>
        {
            if (createsStash)
            {
                newer = PushStash("newer stash");
            }

            UpstreamTaskDialogObserver.Click(window, "Yes");
        });
        using FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        try
        {
            form.Show();
            form.FindControl<ComboBox>("Branches")!.SelectedItem = "feature";
            form.FindControl<RadioButton>("rbStash")!.IsChecked = true;
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            observer.Failure.Should().BeNull();
            observer.Count.Should().Be(createsStash ? 1 : 0);
            File.ReadAllText(file).TrimEnd().Should().Be(createsStash ? "changes from checkout" : "baseline");
            module.GetStashes().Should().HaveCount(createsStash ? 2 : 1);
            if (createsStash)
            {
                module.RevParse("refs/stash@{0}").Should().Be(newer);
            }

            module.RevParse(createsStash ? "refs/stash@{1}" : "refs/stash@{0}").Should().Be(original);
        }
        finally
        {
            form.Close();
        }

        ObjectId PushStash(string content)
        {
            File.WriteAllText(file, content + "\n");
            module.GitExecutable.RunCommand($"stash push -m {content.Quote()}").Should().BeTrue();
            return module.RevParse("refs/stash");
        }
    }

    [AvaloniaTest]
    public void OkClick_should_not_stash_a_clean_working_directory()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.IsDirtyDir().Returns(false);
        commands.StartCommandLineProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<IGitCommand>()).Returns(true);

        FormCheckoutBranch form = new(commands, branch: string.Empty, remote: false);
        form.Show();
        try
        {
            ComboBox branches = form.FindControl<ComboBox>("Branches")!;
            RadioButton stash = form.FindControl<RadioButton>("rbStash")!;
            Button ok = form.FindControl<Button>("Ok")!;

            branches.SelectedItem = "feature";
            stash.IsChecked = true;
            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            commands.DidNotReceive().StashSave(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>());
            commands.DidNotReceive().StashPop(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<string>());
        }
        finally
        {
            if (form.IsVisible)
            {
                form.Close();
            }
        }
    }

    [AvaloniaTest]
    public void OkClick_should_checkout_a_remote_branch_in_a_real_repository()
    {
        string root = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CheckoutRemote-{Guid.NewGuid():N}");
        string upstreamDirectory = Path.Combine(root, "upstream");
        string workingDirectory = Path.Combine(root, "clone");
        Directory.CreateDirectory(upstreamDirectory);
        bool closeProcessDialog = AppSettings.CloseProcessDialog;
        try
        {
            AppSettings.CloseProcessDialog = true;

            using ServiceContainer services = CreateServiceContainer();
            IGitExecutorProvider executorProvider = services.GetRequiredService<IGitExecutorProvider>();

            GitModule upstream = new(executorProvider, upstreamDirectory);
            upstream.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet", "-b", "main" }).Should().BeTrue();
            upstream.SetSetting("user.name", "Avalonia Test");
            upstream.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(Path.Combine(upstreamDirectory, "tracked.txt"), "content");
            upstream.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
            upstream.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
            upstream.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "feature" }).Should().BeTrue();

            GitModule rootModule = new(executorProvider, root);
            rootModule.GitExecutable.RunCommand(new GitArgumentBuilder("clone") { "--quiet", "upstream", "clone" }).Should().BeTrue();

            GitModule module = new(executorProvider, workingDirectory);
            GitUICommands commands = new(services, module);
            FormCheckoutBranch form = new(commands, "origin/feature", remote: true);
            form.Show();
            try
            {
                RadioButton createWithCustomName = form.FindControl<RadioButton>("rbCreateBranchWithCustomName")!;
                Button ok = form.FindControl<Button>("Ok")!;

                createWithCustomName.IsChecked = true;
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();

                form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
                module.GetSelectedBranch().Should().Be("origin_feature", "the tracking branch was created and checked out");
            }
            finally
            {
                if (form.IsVisible)
                {
                    form.Close();
                }
            }
        }
        finally
        {
            AppSettings.CloseProcessDialog = closeProcessDialog;
            TestDirectory.Delete(root);
        }
    }

    [AvaloniaTest]
    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(false, true)]
    public void Remote_checkout_should_warn_before_resetting_the_exact_branch(bool caseDistinctLocal, bool selectExplicitly)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("checkout-case");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m base").Should().BeTrue();
        string startBranch = module.GetSelectedBranch();
        ObjectId baseCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty -m advanced").Should().BeTrue();
        ObjectId advancedCommit = module.GetCurrentCheckout();
        string alternateRef = caseDistinctLocal ? "refs/heads/Topic" : "refs/remotes/origin/Topic";
        ObjectId alternateCommit = caseDistinctLocal ? baseCommit : advancedCommit;
        module.GitExecutable.RunCommand($"update-ref {alternateRef} {alternateCommit}").Should().BeTrue();
        module.GitExecutable.RunCommand("pack-refs --all --prune").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/heads/topic {advancedCommit}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/topic {baseCommit}").Should().BeTrue();
        module.SetSetting("remote.origin.url", module.WorkingDir);
        module.SetSetting("branch.topic.remote", "origin");
        module.SetSetting("branch.topic.merge", "refs/heads/topic");

        IGitRef[] caseDistinctRefs = module.GetRefs(caseDistinctLocal ? RefsFilter.Heads : RefsFilter.Remotes)
            .Where(reference => reference.CompleteName.Equals(alternateRef, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        caseDistinctRefs.Select(reference => reference.ObjectId).Should().Equal(
            alternateCommit, caseDistinctLocal ? advancedCommit : baseCommit);

        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Exclamation,
            Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(WinFormsShims.DialogResult.No);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            using ServiceContainer services = CreateServiceContainer();
            string initialSelection = selectExplicitly ? "origin/Topic" : "origin/topic";
            using FormCheckoutBranch form = new(new GitUICommands(services, module), initialSelection, remote: true);
            form.Show();
            ComboBox branches = form.FindControl<ComboBox>("Branches")!;
            if (selectExplicitly)
            {
                branches.SelectedItem = branches.ItemsSource!.Cast<string>().Single(branch => branch == "origin/topic");
                Dispatcher.UIThread.RunJobs();
            }

            branches.Text.Should().Be("origin/topic");
            branches.SelectedItem.Should().Be("origin/topic");
            form.FindControl<RadioButton>("rbResetBranch")!.IsChecked = true;
            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            messages.Received(1).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Is<string?>(message => message != null && message.Contains("topic", StringComparison.Ordinal)),
                Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Exclamation,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
            module.RevParse("refs/heads/topic").Should().Be(advancedCommit);
            module.GetSelectedBranch().Should().Be(startBranch);
        }
        finally
        {
            hostField.SetValue(null, previous);
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Remote_checkout_should_check_refs_again_before_resetting_a_branch(bool remoteChanged)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("checkout-refresh");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m base").Should().BeTrue();
        string startBranch = module.GetSelectedBranch();
        ObjectId baseCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty -m advanced").Should().BeTrue();
        ObjectId advancedCommit = module.GetCurrentCheckout();
        ObjectId initialTip = remoteChanged ? advancedCommit : baseCommit;
        module.GitExecutable.RunCommand($"update-ref refs/heads/topic {initialTip}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/topic {initialTip}").Should().BeTrue();
        module.SetSetting("remote.origin.url", module.WorkingDir);
        module.SetSetting("branch.topic.remote", "origin");
        module.SetSetting("branch.topic.merge", "refs/heads/topic");

        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Exclamation,
            Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(WinFormsShims.DialogResult.No);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            using ServiceContainer services = CreateServiceContainer();
            using FormCheckoutBranch form = new(new GitUICommands(services, module), "origin/topic", remote: true);
            form.Show();
            form.FindControl<ComboBox>("Branches")!.SelectedItem.Should().Be("origin/topic");
            form.FindControl<RadioButton>("rbResetBranch")!.IsChecked = true;

            string changedRef = remoteChanged ? "refs/remotes/origin/topic" : "refs/heads/topic";
            ObjectId changedTip = remoteChanged ? baseCommit : advancedCommit;
            module.GitExecutable.RunCommand($"update-ref {changedRef} {changedTip} {initialTip}").Should().BeTrue();

            form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            module.RevParse("refs/heads/topic").Should().Be(advancedCommit);
            module.GetSelectedBranch().Should().Be(startBranch);
            messages.Received(1).Show(Arg.Any<WinFormsShims.IWin32Window?>(),
                Arg.Is<string?>(message => message != null && message.Contains("topic", StringComparison.Ordinal)),
                Arg.Any<string?>(), WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Exclamation,
                Arg.Any<WinFormsShims.MessageBoxDefaultButton>());
        }
        finally
        {
            hostField.SetValue(null, previous);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase("approved")]
    [TestCase("dismissed")]
    [TestCase("move-local")]
    [TestCase("move-remote")]
    [TestCase("repeat")]
    public void Remote_checkout_should_keep_one_request_and_only_reset_the_reviewed_refs(string change)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("checkout-modal-reset");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m base").Should().BeTrue();
        string startingBranch = module.GetSelectedBranch();
        ObjectId baseTip = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty -m middle").Should().BeTrue();
        ObjectId middleTip = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --allow-empty -m newest").Should().BeTrue();
        ObjectId newestTip = module.GetCurrentCheckout();
        ObjectId localTip = change == "move-local" ? middleTip : newestTip;
        module.GitExecutable.RunCommand($"update-ref refs/heads/topic {localTip}").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/topic {baseTip}").Should().BeTrue();
        module.SetSetting("remote.origin.url", module.WorkingDir);
        module.SetSetting("branch.topic.remote", "origin");
        module.SetSetting("branch.topic.merge", "refs/heads/topic");

        using ServiceContainer services = CreateServiceContainer();
        using FormCheckoutBranch form = new(new GitUICommands(services, module), "origin/topic", remote: true);
        Button checkout = form.FindControl<Button>("Ok")!;
        FieldInfo hostField = typeof(WinFormsShims.ShimHost).GetField("_messageBoxHost", BindingFlags.Static | BindingFlags.NonPublic)!;
        object? previous = hostField.GetValue(null);
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        int approvals = 0;
        messages.Show(Arg.Any<WinFormsShims.IWin32Window?>(), Arg.Any<string?>(), Arg.Any<string?>(),
            WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Exclamation,
            Arg.Any<WinFormsShims.MessageBoxDefaultButton>()).Returns(_ =>
            {
                if (++approvals > 1)
                {
                    return WinFormsShims.DialogResult.No;
                }

                switch (change)
                {
                    case "dismissed":
                        return WinFormsShims.DialogResult.Cancel;
                    case "move-local":
                        module.GitExecutable.RunCommand($"update-ref refs/heads/topic {newestTip} {middleTip}").Should().BeTrue();
                        break;
                    case "move-remote":
                        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/topic {middleTip} {baseTip}").Should().BeTrue();
                        break;
                    case "repeat":
                        checkout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        break;
                }

                return WinFormsShims.DialogResult.Yes;
            });

        WinFormsShims.ShimHost.MessageBoxHost = messages;
        try
        {
            form.Show();
            form.FindControl<RadioButton>("rbResetBranch")!.IsChecked = true;

            checkout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            bool didReset = change is "approved" or "repeat";
            approvals.Should().Be(change is "move-local" or "move-remote" ? 2 : 1);
            module.RevParse("refs/heads/topic").Should().Be(didReset ? baseTip : newestTip);
            module.GetSelectedBranch().Should().Be(didReset ? "topic" : startingBranch);
        }
        finally
        {
            hostField.SetValue(null, previous);
        }
    }

    [AvaloniaTest]
    [TestCase("rbDontCreate", "")]
    [TestCase("rbCreateBranchWithCustomName", "origin_topic")]
    [TestCase("rbResetBranch", "topic")]
    public void Remote_checkout_should_use_the_selected_ref_when_a_tag_has_the_same_name(string optionName, string expectedBranch)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog = true;
        using GitModuleTestHelper repository = new("checkout-remote");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --allow-empty -m base").Should().BeTrue();
        ObjectId baseCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("branch topic").Should().BeTrue();
        module.GitExecutable.RunCommand("tag origin/topic").Should().BeTrue();
        module.GitExecutable.RunCommand("commit --allow-empty -m advanced").Should().BeTrue();
        ObjectId remoteCommit = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("remote") { "add", "origin", module.WorkingDir.Quote() }).Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/topic {remoteCommit}").Should().BeTrue();
        module.RevParse("refs/tags/origin/topic").Should().Be(baseCommit);
        module.RevParse("refs/remotes/origin/topic").Should().Be(remoteCommit);

        using IDisposable processOpened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                Button ok = process.FindControl<Button>("Ok")!;
                ok.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Button.IsEnabledProperty && ok.IsEnabled && process.ErrorOccurred())
                    {
                        Dispatcher.UIThread.Post(process.Close);
                    }
                };
                if (ok.IsEnabled && process.ErrorOccurred())
                {
                    Dispatcher.UIThread.Post(process.Close);
                }
            }
        });
        using ServiceContainer services = CreateServiceContainer();
        using FormCheckoutBranch form = new(new GitUICommands(services, module), "origin/topic", remote: true);
        form.Show();
        form.FindControl<RadioButton>(optionName)!.IsChecked = true;

        form.FindControl<Button>("Ok")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        module.GetCurrentCheckout().Should().Be(remoteCommit);
        module.GetSelectedBranch(emptyIfDetached: true).Should().Be(expectedBranch);
        module.RevParse("refs/tags/origin/topic").Should().Be(baseCommit);
        if (optionName == "rbCreateBranchWithCustomName")
        {
            module.GetSetting("branch.origin_topic.remote").Should().Be("origin");
            module.GetSetting("branch.origin_topic.merge").Should().Be("refs/heads/topic");
        }
    }

    [Test]
    public void StartCheckoutBranch_should_honor_pre_checkout_cancellation()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        GitUICommands commands = new(Substitute.For<IServiceProvider>(), module);
        commands.PreCheckoutBranch += (_, e) => e.Cancel = true;

        bool result = commands.StartCheckoutBranch(owner: null);

        result.Should().BeFalse();
        module.Received(1).IsValidGitWorkingDir();
    }

    [Test]
    public void DoActionOnRepo_should_notify_after_a_successful_action()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsValidGitWorkingDir().Returns(true);
        GitUICommands commands = new(Substitute.For<IServiceProvider>(), module);
        int notifications = 0;
        commands.PostRepositoryChanged += (_, _) => notifications++;

        bool result = commands.DoActionOnRepo(() => true);

        result.Should().BeTrue();
        notifications.Should().Be(1);
    }

    internal static (IGitUICommands Commands, IGitModule Module) CreateCommands(params string[] branchNames)
    {
        IReadOnlyList<IGitRef> branches = branchNames.Select(CreateBranch).ToList();
        IReadOnlyList<IGitRef> remoteBranches = branchNames.Select(name => CreateBranch($"origin/{name}")).ToList();
        IGitModule module = Substitute.For<IGitModule>();
        module.IsDirtyDir().Returns(false);
        module.GetCurrentCheckout().Returns(default(ObjectId));
        module.GetRefs(RefsFilter.Heads).Returns(branches);
        module.GetRefs(RefsFilter.Remotes).Returns(remoteBranches);
        module.GetRemoteNames().Returns(["origin"]);
        module.GetLocalTrackingBranchName(Arg.Any<string>(), Arg.Any<string>()).Returns((string?)null);
        module.CheckBranchFormat(Arg.Any<string>()).Returns(true);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(Substitute.For<IGitBranchNameNormaliser>());
        commands.GetService(typeof(IScriptsRunner)).Returns(new TestScriptEventRecorder());
        return (commands, module);

        static IGitRef CreateBranch(string name)
        {
            IGitRef branch = Substitute.For<IGitRef>();
            branch.Name.Returns(name);
            return branch;
        }
    }

    private static void ConfigureAutoStash(IGitUICommands commands, IGitModule module)
    {
        ObjectId id = ObjectId.Parse("3333333333333333333333333333333333333333");
        bool saved = false;
        module.GitExecutable.Returns(_ =>
        {
            MockExecutable git = new();
            string output = saved ? $"stash@{{0}}\0{id}\0saved changes" : "";
            git.StageOutput(StashSelection.ListArguments, output);
            return git;
        });
        module.RevParse("stash@{0}").Returns(id);
        commands.StashSave(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(_ =>
            {
                saved = true;
                return true;
            });
    }

    private static ServiceContainer CreateServiceContainer()
    {
        ServiceContainer services = new();
        GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
        System.IO.Abstractions.FileSystem fileSystem = new();
        GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
        services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
        services.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
        services.AddService<GitCommands.UserRepositoryHistory.IRepositoryDescriptionProvider>(new GitCommands.UserRepositoryHistory.RepositoryDescriptionProvider(gitDirectoryResolver));
        GitCommands.ServiceContainerRegistry.RegisterServices(services);
        GitUI.ServiceContainerRegistry.RegisterServices(services);
        return services;
    }
}
