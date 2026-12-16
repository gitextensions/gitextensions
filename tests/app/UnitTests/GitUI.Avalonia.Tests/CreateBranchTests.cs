using System.ComponentModel.Design;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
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
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Theming;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class CreateBranchTests
{
    private static readonly ObjectId RevisionId = ObjectId.Parse("0123456789012345678901234567890123456789");

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public void FormCreateBranch_should_construct_with_commit_chooser()
    {
        FormCreateBranch form = new();

        form.FindControl<CommitSummaryUserControl>("commitSummaryUserControl1").Should().NotBeNull();
        CommitPickerSmallControl picker = form.FindControl<CommitPickerSmallControl>("commitPicker")
            ?? throw new InvalidOperationException("Commit picker was not created.");
        Button pickCommit = picker.FindControl<Button>("buttonPickCommit")
            ?? throw new InvalidOperationException("Pick-commit button was not created.");
        pickCommit.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormCreateBranch_should_keep_the_native_disabled_checked_indicator(bool dark)
    {
        using FormCreateBranch form = new() { RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light };
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.FindControl<CheckBox>("chkCreateOrphan")!.Bounds.Width.Should().BeGreaterThanOrEqualTo(101);
            CheckBox clear = form.FindControl<CheckBox>("chkClearOrphan")!;
            clear.IsEnabled.Should().BeFalse();
            clear.IsChecked.Should().BeTrue();
            clear.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#4A4A4A" : "#C3C3C3"));
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCreateBranch_should_show_the_native_group_frames_in_dark_theme()
    {
        using FormCreateBranch form = new() { RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark };
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.TryFindResource("GitExtensionsNativeGroupBoxBorderBrush", form.ActualThemeVariant, out object? expected).Should().BeTrue();
            Control summary = form.FindControl<CommitSummaryUserControl>("commitSummaryUserControl1")!
                .FindControl<Control>("groupBox1")!;
            Control orphan = form.FindControl<Control>("grpOrphan")!;
            foreach (Control group in new[] { summary, orphan })
            {
                Border frame = group.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_GroupBoxFrame");
                frame.BorderBrush.Should().BeSameAs(expected);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormCreateBranch_should_use_existing_translation_keys_once()
    {
        FormCreateBranch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "$this", "Text", "Create branch");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "chkCheckoutAfterCreate", "Text", "Checkout &after create");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "chkClearOrphan", "toolTip", "Remove files from the working directory and from the index");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "chkCreateOrphan", "Text", "Create or&phan");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "cmdOk", "Text", "&Create branch");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "grpOrphan", "Text", "Orphan");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "label1", "Text", "&Branch name");
        translation.Received(1).AddTranslationItem(nameof(FormCreateBranch), "lblCreateBranch", "Text", "Create b&ranch at this revision");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void FormCreateBranch_should_fit_the_translated_orphan_and_create_captions()
    {
        using TranslationTestScope translation = new("French");
        (IGitUICommands commands, _) = CreateCommands();
        using FormCreateBranch form = new(commands, RevisionId, newBranchNamePrefix: "feature");
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            CheckBox orphan = form.FindControl<CheckBox>("chkCreateOrphan")!;
            CheckBox clear = form.FindControl<CheckBox>("chkClearOrphan")!;
            IconButton create = form.FindControl<IconButton>("cmdOk")!;
            foreach (ContentControl control in new ContentControl[] { orphan, clear, create })
            {
                string caption = AvaloniaTranslationUtils.RemoveAvaloniaMnemonics((string)control.Content!);
                Typeface typeface = new(control.FontFamily, control.FontStyle, control.FontWeight, control.FontStretch);
                FormattedText text = new(caption, CultureInfo.InvariantCulture, control.FlowDirection, typeface, control.FontSize, Brushes.Black);
                AccessText captionControl = control.GetVisualDescendants().OfType<AccessText>().Single();
                Point captionOrigin = captionControl.TranslatePoint(default, control)!.Value;
                control.Bounds.Width.Should().BeGreaterThanOrEqualTo(captionOrigin.X + text.Width,
                    "the translated caption and its native indicator or image should fit");
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormCreateBranch_should_fit_the_translated_revision_caption(bool orphan)
    {
        using TranslationTestScope translation = new("German");
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(default(ObjectId));
        module.IsBareRepository().Returns(false);

        using FormCreateBranch form = new(commands, orphan ? default : RevisionId, newBranchNamePrefix: "feature");
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            Label label = form.FindControl<Label>("lblCreateBranch")!;
            TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")!;
            CommitPickerSmallControl picker = form.FindControl<CommitPickerSmallControl>("commitPicker")!;
            string caption = ((string)label.Content!).Replace("_", "", StringComparison.Ordinal);
            caption.Should().Be(orphan
                ? "Verwaister Branch wird erstellt (Repository hat keine Commits)"
                : "Branch bei dieser Revision erstellen");
            Typeface typeface = new(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
            FormattedText text = new(caption, CultureInfo.InvariantCulture, label.FlowDirection, typeface, label.FontSize, Brushes.Black);
            label.Bounds.Width.Should().BeGreaterThanOrEqualTo(text.Width,
                "the source table sizes the cell for the translated caption");

            if (orphan)
            {
                picker.IsVisible.Should().BeFalse();
                label.Bounds.Right.Should().Be(branchName.Bounds.Right, "the orphan caption spans both columns");
            }
            else
            {
                picker.IsVisible.Should().BeTrue();
                picker.Bounds.Left.Should().Be(branchName.Bounds.Left, "both input controls align in the second column");
                label.Bounds.Right.Should().BeLessThan(picker.Bounds.Left);
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void CommitSummaryUserControl_should_use_existing_translation_keys_once()
    {
        CommitSummaryUserControl control = new();
        ITranslation translation = Substitute.For<ITranslation>();

        control.AddTranslationItems(translation);
        control.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "_noRevision", "Text", "No revision");
        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "_notAvailable", "Text", "n/a");
        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "labelAuthorCaption", "Text", "Author:");
        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "labelBranchesCaption", "Text", "Branch(es):");
        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "labelDateCaption", "Text", "Commit date:");
        translation.Received(1).AddTranslationItem(nameof(CommitSummaryUserControl), "labelTagsCaption", "Text", "Tag(s):");

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => string.Join('.', call.GetArguments().Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(emittedKeys.Length);
    }

    [AvaloniaTest]
    public void CommitSummaryUserControl_should_preserve_revision_ref_emphasis_and_clear_it_with_the_revision()
    {
        AvaloniaThemeResources.Apply(Application.Current!, ThemeModule.Settings);
        GitRevision revision = new(RevisionId)
        {
            Author = "Avalonia Contributor",
            Subject = "Restore branch operation parity",
            CommitUnixTime = new DateTimeOffset(2026, 8, 21, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds(),
            Refs =
            [
                new GitRef(null!, RevisionId, "refs/heads/feature/reset-target"),
                new GitRef(null!, RevisionId, "refs/tags/v1.0"),
            ],
        };
        CommitSummaryUserControl control = new() { Width = 521, Height = 150, Revision = revision };
        Window host = new() { Width = 521, Height = 150, Content = control };

        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();

            TextBlock author = control.FindControl<TextBlock>("labelAuthor")!;
            TextBlock message = control.FindControl<TextBlock>("labelMessage")!;
            TextBlock branches = control.FindControl<TextBlock>("labelBranches")!;
            TextBlock tags = control.FindControl<TextBlock>("labelTags")!;

            author.Text.Should().Be("Avalonia Contributor");
            author.FontWeight.Should().Be(FontWeight.Bold);
            message.Text.Should().Be("Restore branch operation parity");
            message.FontWeight.Should().Be(FontWeight.Bold);
            branches.Text.Should().Be("feature/reset-target");
            branches.FontWeight.Should().Be(FontWeight.Bold);
            branches.Background.Should().NotBeNull();
            tags.Text.Should().Be("v1.0");
            tags.FontWeight.Should().Be(FontWeight.Bold);
            tags.Background.Should().NotBeNull();

            control.Revision = new GitRevision(RevisionId);
            branches.Text.Should().Be("n/a");
            branches.Background.Should().BeNull();
            tags.Text.Should().Be("n/a");
            tags.Background.Should().BeNull();

            control.Revision = revision;
            host.UpdateLayout();
            TextBlock currentHeading = control.GetVisualDescendants().OfType<TextBlock>()
                .Single(text => text.Text == RevisionId.ToShortString());
            currentHeading.Bounds.Width.Should().BeGreaterThanOrEqualTo(currentHeading.TextLayout.Width);
            control.Revision = null;

            branches.Text.Should().Be("---");
            tags.Text.Should().Be("---");
            control.TryFindResource("GitExtensionsKnownColorControlBrush", control.ActualThemeVariant, out object? neutralBrush)
                .Should().BeTrue();
            IBrush expectedNeutral = neutralBrush.Should().BeAssignableTo<IBrush>().Which;
            branches.Background.Should().Be(expectedNeutral);
            tags.Background.Should().Be(expectedNeutral);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void CommitSummaryUserControl_should_wrap_the_subject_without_overlapping_revision_details()
    {
        CommitSummaryUserControl control = new()
        {
            Revision = new GitRevision(RevisionId)
            {
                Subject = "Preserve the commit summary when a source revision has a long subject that wraps to the next line",
                Author = "Original Author",
            },
        };
        Window host = new() { Width = 350, Height = 150, Content = control };
        try
        {
            host.Show();
            host.UpdateLayout();
            TextBlock message = control.FindControl<TextBlock>("labelMessage")!;
            TextBlock author = control.FindControl<TextBlock>("labelAuthor")!;
            TextBlock tags = control.FindControl<TextBlock>("labelTags")!;
            TextBlock tagsCaption = control.FindControl<TextBlock>("labelTagsCaption")!;
            double subjectBottom = message.TranslatePoint(default, control)!.Value.Y + message.Bounds.Height;
            double authorTop = author.TranslatePoint(default, control)!.Value.Y;
            double tagsBottom = tags.TranslatePoint(default, control)!.Value.Y + tags.Bounds.Height;

            message.Bounds.Height.Should().BeInRange(25, 50);
            message.TextLayout.TextLines.Should().HaveCountGreaterThan(1);
            message.TextLayout.Height.Should().BeLessThanOrEqualTo(message.Bounds.Height);
            subjectBottom.Should().BeLessThanOrEqualTo(authorTop);
            tags.Bounds.Height.Should().BeGreaterThanOrEqualTo(16);
            tags.TextLayout.Height.Should().BeLessThanOrEqualTo(tags.Bounds.Height);
            tagsCaption.TextLayout.Height.Should().BeLessThanOrEqualTo(tagsCaption.Bounds.Height);
            tagsBottom.Should().BeLessThanOrEqualTo(control.Bounds.Height);

            host.Width = 800;
            host.UpdateLayout();
            message.Bounds.Height.Should().Be(15);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void CreateClick_should_keep_one_branch_and_its_approved_checkout(bool checkout, bool close)
    {
        using GitModuleTestHelper repository = new("create-approved-branch");
        GitModule module = repository.Module;
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m first").Should().BeTrue();
        ObjectId target = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("commit --quiet --allow-empty -m next").Should().BeTrue();
        ObjectId original = module.GetCurrentCheckout();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        IGitBranchNameNormaliser normaliser = Substitute.For<IGitBranchNameNormaliser>();
        normaliser.Normalise(Arg.Any<string>(), Arg.Any<GitBranchNameOptions>()).Returns(call => call.ArgAt<string>(0));
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(normaliser);
        using FormCreateBranch form = new(commands, target) { CheckoutAfterCreation = checkout };
        form.Show();
        TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")!;
        CheckBox checkoutAfterCreate = form.FindControl<CheckBox>("chkCheckoutAfterCreate")!;
        Button create = form.FindControl<Button>("cmdOk")!;
        branchName.Text = "approved";
        checkoutAfterCreate.IsChecked = checkout;
        List<ArgumentString> creations = [];
        commands.StartGitCommandProcessDialog(form, Arg.Any<ArgumentString>()).Returns(call =>
        {
            ArgumentString arguments = call.Arg<ArgumentString>();
            creations.Add(arguments);
            if (creations.Count == 1)
            {
                using InitializedTestForm process = new() { Title = "Create approved branch" };
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (!close)
                        {
                            branchName.Text = "later";
                            checkoutAfterCreate.IsChecked = !checkout;
                            form.ClickControl(create);
                        }
                    }
                    finally
                    {
                        process.Close();
                        if (close)
                        {
                            form.Close();
                        }
                    }
                }, DispatcherPriority.ApplicationIdle);
                process.ShowDialog(form);
            }

            return module.GitExecutable.RunCommand(arguments);
        });

        try
        {
            Dispatcher.UIThread.RunJobs();
            form.ClickControl(create);

            creations.Should().ContainSingle();
            module.RevParse("refs/heads/approved").Should().Be(target);
            module.GetRefs(RefsFilter.Heads).Select(branch => branch.LocalName).Should().NotContain("later");
            module.GetCurrentCheckout().Should().Be(checkout ? target : original);
            commands.Received(checkout && !close ? 1 : 0).UpdateSubmodules(form);
            form.DialogResult.Should().Be(close ? WinFormsShims.DialogResult.None : WinFormsShims.DialogResult.OK);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void CreateClick_should_run_checkout_branch_command()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        ObjectId originalId = ObjectId.Parse("abcdefabcdefabcdefabcdefabcdefabcdefabcd");
        module.GetCurrentCheckout().Returns(originalId);
        ArgumentString? executedArguments = null;
        commands.StartGitCommandProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Do<ArgumentString>(arguments => executedArguments = arguments))
            .Returns(true);

        FormCreateBranch form = new(commands, RevisionId, newBranchNamePrefix: "feature");
        TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")
            ?? throw new InvalidOperationException("Branch name field was not created.");
        CheckBox checkout = form.FindControl<CheckBox>("chkCheckoutAfterCreate")
            ?? throw new InvalidOperationException("Checkout option was not created.");
        Button create = form.FindControl<Button>("cmdOk")
            ?? throw new InvalidOperationException("Create button was not created.");

        branchName.Text = "feature/new";
        checkout.IsChecked = true;
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        executedArguments.Should().NotBeNull();
        executedArguments!.Value.ToString().Should().Be($"checkout -b \"feature/new\" {RevisionId}");
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        module.Received(1).CheckBranchFormat("feature/new");
        commands.Received(1).UpdateSubmodules(form);
    }

    [AvaloniaTest]
    public void CreateClick_should_not_update_submodules_when_checkout_does_not_move_head()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands();
        module.GetCurrentCheckout().Returns(RevisionId);
        commands.StartGitCommandProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Any<ArgumentString>())
            .Returns(true);

        FormCreateBranch form = new(commands, RevisionId, newBranchNamePrefix: "feature");
        TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")!;
        Button create = form.FindControl<Button>("cmdOk")!;

        branchName.Text = "feature/current";
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
        commands.DidNotReceive().UpdateSubmodules(Arg.Any<WinFormsShims.IWin32Window>());
    }

    [AvaloniaTest]
    public void CreateClick_should_run_orphan_branch_command_for_empty_repository()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetCurrentCheckout().Returns(default(ObjectId));
        module.IsBareRepository().Returns(false);
        module.CheckBranchFormat(Arg.Any<string>()).Returns(true);

        IGitBranchNameNormaliser normaliser = Substitute.For<IGitBranchNameNormaliser>();
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(normaliser);
        ArgumentString? executedArguments = null;
        commands.StartGitCommandProcessDialog(
                Arg.Any<WinFormsShims.IWin32Window>(),
                Arg.Do<ArgumentString>(arguments => executedArguments = arguments))
            .Returns(true);

        FormCreateBranch form = new(commands, default);
        TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")
            ?? throw new InvalidOperationException("Branch name field was not created.");
        Button create = form.FindControl<Button>("cmdOk")
            ?? throw new InvalidOperationException("Create button was not created.");

        branchName.Text = "new-root";
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        executedArguments.Should().NotBeNull();
        executedArguments!.Value.ToString().Should().Be("checkout --orphan new-root");
        form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    public void CreateClick_should_create_branch_in_real_repository()
    {
        string workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CreateBranch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            using ServiceContainer services = new();
            GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
            System.IO.Abstractions.FileSystem fileSystem = new();
            GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
            services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
            services.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
            GitCommands.ServiceContainerRegistry.RegisterServices(services);

            GitModule module = new(services.GetRequiredService<IGitExecutorProvider>(), workingDirectory);
            module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" }).Should().BeTrue();
            module.SetSetting("user.name", "Avalonia Test");
            module.SetSetting("user.email", "avalonia@example.com");
            File.WriteAllText(Path.Combine(workingDirectory, "tracked.txt"), "content");
            module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" }).Should().BeTrue();
            module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" }).Should().BeTrue();
            ObjectId revisionId = module.GetCurrentCheckout();

            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(Arg.Any<Type>()).Returns(call => services.GetService(call.Arg<Type>()));
            commands.StartGitCommandProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<ArgumentString>())
                .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<ArgumentString>(1)));

            FormCreateBranch form = new(commands, revisionId);
            TextBox branchName = form.FindControl<TextBox>("BranchNameTextBox")
                ?? throw new InvalidOperationException("Branch name field was not created.");
            CheckBox checkout = form.FindControl<CheckBox>("chkCheckoutAfterCreate")
                ?? throw new InvalidOperationException("Checkout option was not created.");
            Button create = form.FindControl<Button>("cmdOk")
                ?? throw new InvalidOperationException("Create button was not created.");

            branchName.Text = "avalonia-smoke";
            checkout.IsChecked = false;
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            module.GetRefs(RefsFilter.Heads).Select(gitRef => gitRef.Name).Should().Contain("avalonia-smoke");
        }
        finally
        {
            TestDirectory.Delete(workingDirectory);
        }
    }

    [AvaloniaTest]
    [TestCase(false, null)]
    [TestCase(true, null)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void CreateClick_should_clear_an_orphan_branch_only_when_the_tracked_files_can_be_removed(bool clear, bool? stageLocalChange)
    {
        string workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.CreateBranch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            using ServiceContainer services = new();
            GitExtUtils.ServiceContainerRegistry.RegisterServices(services);
            System.IO.Abstractions.FileSystem fileSystem = new();
            GitDirectoryResolver gitDirectoryResolver = new(fileSystem);
            services.AddService<System.IO.Abstractions.IFileSystem>(fileSystem);
            services.AddService<IGitDirectoryResolver>(gitDirectoryResolver);
            GitCommands.ServiceContainerRegistry.RegisterServices(services);

            IGitExecutorProvider provider = services.GetRequiredService<IGitExecutorProvider>();
            GitModule module = new(provider, workingDirectory);
            module.GitExecutable.RunCommand("init --quiet --template=").Should().BeTrue();
            module = new GitModule(provider, workingDirectory);
            module.SetSetting("user.name", "Avalonia Test");
            module.SetSetting("user.email", "avalonia@example.com");
            string trackedFile = Path.Combine(workingDirectory, "nested", "tracked.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(trackedFile)!);
            File.WriteAllText(trackedFile, "original");
            module.GitExecutable.RunCommand("add -- nested/tracked.txt").Should().BeTrue();
            module.GitExecutable.RunCommand("commit --quiet -m initial").Should().BeTrue();
            ObjectId initial = module.GetCurrentCheckout();
            string initialBranch = module.GitExecutable.GetOutput("symbolic-ref --short HEAD").Trim();

            if (stageLocalChange.HasValue)
            {
                File.WriteAllText(trackedFile, "local edit");
                if (stageLocalChange.Value)
                {
                    module.GitExecutable.RunCommand("add -- nested/tracked.txt").Should().BeTrue();
                }
            }

            string untrackedFile = Path.Combine(workingDirectory, "untracked.txt");
            File.WriteAllText(untrackedFile, "keep me");
            string initialStatus = module.GitExecutable.GetOutput("status --porcelain --untracked-files=no");

            IGitUICommands commands = Substitute.For<IGitUICommands>();
            commands.Module.Returns(module);
            commands.GetService(Arg.Any<Type>()).Returns(call => services.GetService(call.Arg<Type>()));
            commands.StartGitCommandProcessDialog(Arg.Any<WinFormsShims.IWin32Window>(), Arg.Any<ArgumentString>())
                .Returns(call => module.GitExecutable.RunCommand(call.ArgAt<ArgumentString>(1)));

            using FormCreateBranch form = new(commands, initial);
            form.Show();
            form.FindControl<TextBox>("BranchNameTextBox")!.Text = "new-root";
            form.FindControl<CheckBox>("chkCreateOrphan")!.IsChecked = true;
            form.FindControl<CheckBox>("chkClearOrphan")!.IsChecked = clear;
            form.FindControl<Button>("cmdOk")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            File.ReadAllText(untrackedFile).Should().Be("keep me");
            if (stageLocalChange.HasValue)
            {
                File.Exists(trackedFile).Should().BeTrue("the clear option must preserve unpublished edits");
                File.ReadAllText(trackedFile).Should().Be("local edit");
                form.DialogResult.Should().Be(WinFormsShims.DialogResult.None);
                form.IsVisible.Should().BeTrue();
                module.GetCurrentCheckout().Should().Be(initial);
                module.GitExecutable.GetOutput("symbolic-ref --short HEAD").Trim().Should().Be(initialBranch);
                module.GitExecutable.GetOutput("status --porcelain --untracked-files=no").Should().Be(initialStatus);
                return;
            }

            form.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
            module.GitExecutable.GetOutput("symbolic-ref --short HEAD").Trim().Should().Be("new-root");
            File.Exists(trackedFile).Should().Be(!clear);
            module.GitExecutable.GetOutput("ls-files -- nested/tracked.txt").Trim().Should().Be(clear ? string.Empty : "nested/tracked.txt");
        }
        finally
        {
            TestDirectory.Delete(workingDirectory);
        }
    }

    [Test]
    public void StartCreateBranchDialog_should_reject_bare_repository()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.IsBareRepository().Returns(true);
        GitUICommands commands = new(Substitute.For<IServiceProvider>(), module);

        commands.StartCreateBranchDialog(objectId: RevisionId).Should().BeFalse();
    }

    private static (IGitUICommands Commands, IGitModule Module) CreateCommands()
    {
        GitRevision revision = new(RevisionId)
        {
            Author = "A. U. Thor",
            CommitUnixTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Subject = "Initial revision",
        };
        IGitModule module = Substitute.For<IGitModule>();
        module.RevParse(RevisionId.ToString()).Returns(RevisionId);
        module.GetRevision(RevisionId, shortFormat: true, loadRefs: true).Returns(revision);
        module.CheckBranchFormat(Arg.Any<string>()).Returns(true);

        IGitBranchNameNormaliser normaliser = Substitute.For<IGitBranchNameNormaliser>();
        normaliser.Normalise(Arg.Any<string>(), Arg.Any<GitBranchNameOptions>())
            .Returns(call => call.ArgAt<string>(0));

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.GetService(typeof(IGitBranchNameNormaliser)).Returns(normaliser);
        return (commands, module);
    }
}
