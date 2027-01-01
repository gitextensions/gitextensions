using System.ComponentModel.Design;
using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.Compat;
using GitUI.Help;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUI.SpellChecker;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class MergeBranchTests
{
    private ServiceContainer _serviceContainer = null!;
    private string _workingDirectory = null!;
    private bool _alwaysShowAdvanced;
    private bool _closeProcessDialog;
    private bool _dontCommitMerge;
    private bool _dontShowHelpImages;

    [SetUp]
    public void SetUp()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();

        _alwaysShowAdvanced = AppSettings.AlwaysShowAdvOpt;
        _closeProcessDialog = AppSettings.CloseProcessDialog;
        _dontCommitMerge = AppSettings.DontCommitMerge;
        _dontShowHelpImages = AppSettings.DontShowHelpImages;
        AppSettings.AlwaysShowAdvOpt.Value = false;
        AppSettings.DontCommitMerge.Value = false;
        AppSettings.DontShowHelpImages.Value = false;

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

        _workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.MergeBranchTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workingDirectory);
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.AlwaysShowAdvOpt.Value = _alwaysShowAdvanced;
        AppSettings.CloseProcessDialog.Value = _closeProcessDialog;
        AppSettings.DontCommitMerge.Value = _dontCommitMerge;
        AppSettings.DontShowHelpImages.Value = _dontShowHelpImages;
        _serviceContainer.Dispose();
        TestDirectory.Delete(_workingDirectory);
    }

    [AvaloniaTest]
    public void FormMergeBranch_should_construct_and_use_existing_translation_keys()
    {
        FormMergeBranch form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);
        form.TranslateItems(translation);

        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "$this", "Text", "Merge branches");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "Currentbranch", "Text", "Into current branch");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "NonDefaultMergeStrategy", "Text", "Use non-default merge strategy");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "Ok", "Text", "&Merge");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "_formMergeBranchHoverShowImageLabelText", "Text", "Hover to see scenario when fast forward is possible.");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "addLogMessages", "Text", "Add log messages");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "addMergeMessage", "Text", "Specify merge message");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "advanced", "Text", "Show advanced options");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "allowUnrelatedHistories", "Text", "Allow unrelated histories");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "fastForward", "Text", "Keep a single branch line if possible (fast forward)");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "groupBox1", "Text", "Merge");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "label2", "Text", "Merge branch");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "noCommit", "Text", "Do not commit");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "noFastForward", "Text", "Always create a new merge commit");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "squash", "Text", "Squash commits");
        translation.Received(1).AddTranslationItem(nameof(FormMergeBranch), "strategyHelp", "Text", "Help");
        form.helpImageDisplayUserControl1.Image1.Should().NotBeNull();
        form.helpImageDisplayUserControl1.Image2.Should().NotBeNull();

        string[] emittedKeys = translation.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(ITranslation.AddTranslationItem))
            .Select(call => call.GetArguments())
            .Where(arguments => Equals(arguments[0], nameof(FormMergeBranch)))
            .Select(arguments => string.Join('.', arguments.Take(3)))
            .ToArray();
        emittedKeys.Distinct(StringComparer.Ordinal).Count().Should().Be(
            emittedKeys.Length,
            "each FormMergeBranch field must be routed through exactly one translation path");
    }

    [AvaloniaTest]
    public void Merge_captions_should_size_to_the_active_font()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        using FormMergeBranch form = new(commands, "feature");
        form.Show();
        try
        {
            foreach (string name in new[] { "Currentbranch", "fastForward", "noFastForward", "noCommit", "advanced" })
            {
                Control caption = form.FindControl<Control>(name)!;
                caption.Width.Should().Be(double.NaN);
                caption.Bounds.Width.Should().BeGreaterThan(0);
            }

            form.Currentbranch.Bounds.Right.Should().BeLessThanOrEqualTo(form.Branches.Bounds.Left);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Merge_branch_reusable_controls_should_use_existing_translation_keys()
    {
        BranchComboBox branchComboBox = new();
        ITranslation branchTranslation = Substitute.For<ITranslation>();
        branchComboBox.AddTranslationItems(branchTranslation);
        branchComboBox.TranslateItems(branchTranslation);
        branchTranslation.Received(1).AddTranslationItem(
            nameof(BranchComboBox),
            "_branchCheckoutError",
            "Text",
            "Branch '{0}' is not selectable, this branch has been removed from the selection.");

        FormSelectMultipleBranches selectBranches = new();
        ITranslation selectionTranslation = Substitute.For<ITranslation>();
        selectBranches.AddTranslationItems(selectionTranslation);
        selectBranches.TranslateItems(selectionTranslation);
        selectionTranslation.Received(1).AddTranslationItem(
            nameof(FormSelectMultipleBranches),
            "$this",
            "Text",
            "Select multiple branches");
        selectionTranslation.Received(1).AddTranslationItem(
            nameof(FormSelectMultipleBranches),
            "okButton",
            "Text",
            "OK");
        selectionTranslation.Received(1).AddTranslationItem(
            nameof(FormSelectMultipleBranches),
            "selectBranchesLabel",
            "Text",
            "Select branches");

        HelpImageDisplayUserControl help = new();
        ITranslation helpTranslation = Substitute.For<ITranslation>();
        help.AddTranslationItems(helpTranslation);
        help.TranslateItems(helpTranslation);
        helpTranslation.Received(1).AddTranslationItem(
            nameof(HelpImageDisplayUserControl),
            "linkLabelHide",
            "Text",
            "Hide help");
        helpTranslation.Received(1).AddTranslationItem(
            nameof(HelpImageDisplayUserControl),
            "linkLabelShowHelp",
            "Text",
            "Show\r\nhelp");
    }

    [AvaloniaTest]
    public void Help_image_should_require_a_new_hover_after_enabling_the_alternate_image()
    {
        using AppSettingsTestScope settings = new();
        HelpImageDisplayUserControl help = new()
        {
            Image1 = GitUI.Properties.Images.HelpCommandMerge,
            Image2 = GitUI.Properties.Images.HelpCommandMergeFastForward,
            IsExpanded = true,
        };
        Window host = new()
        {
            Width = 800,
            Height = 600,
            Content = new Border { Padding = new Avalonia.Thickness(40), Child = help },
        };
        host.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            GitUI.Compat.WinFormsControls.PictureBox picture = help.FindControl<GitUI.Compat.WinFormsControls.PictureBox>("pictureBox1")!;
            Avalonia.Point point = picture.TranslatePoint(
                new Avalonia.Point(picture.Bounds.Width / 2, picture.Bounds.Height / 2), host)!.Value;
            host.MouseMove(point, RawInputModifiers.None);
            picture.IsPointerOver.Should().BeTrue();
            picture.Source.Should().BeSameAs(help.Image1);

            help.IsOnHoverShowImage2 = true;

            picture.Source.Should().BeSameAs(help.Image1, "the original ignores entry while alternate hover is disabled");
            host.MouseMove(new Avalonia.Point(3, 3), RawInputModifiers.None);
            host.MouseMove(point, RawInputModifiers.None);
            picture.Source.Should().BeSameAs(help.Image2);
            host.MouseMove(new Avalonia.Point(3, 3), RawInputModifiers.None);
            picture.Source.Should().BeSameAs(help.Image1);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Expanded_help_should_not_add_its_pre_attach_width_to_the_host_twice()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        FormMergeBranch form = new(commands, "feature") { Width = 783 };

        form.Show();
        Dispatcher.UIThread.RunJobs();

        form.Width.Should().Be(783);
        form.Close();
    }

    [AvaloniaTest]
    [TestCase(40)]
    [TestCase(289)]
    public void Help_image_changes_should_resize_the_unshown_logical_host_from_its_designer_width(int designerWidth)
    {
        HelpImageDisplayUserControl help = new() { IsExpanded = true, Width = designerWidth };
        Window host = new() { Width = 674, MinWidth = 674, Content = new StackPanel { Children = { help } } };
        try
        {
            host.IsVisible.Should().BeFalse();

            help.Image1 = GitUI.Properties.Images.HelpPullFetch;

            double expectedWidth = 674 + GitUI.Properties.Images.HelpPullFetch.PixelSize.Width - designerWidth;
            host.Width.Should().Be(expectedWidth);
            host.MinWidth.Should().Be(expectedWidth);
            help.Image1 = GitUI.Properties.Images.HelpPullFetch;
            host.Width.Should().Be(expectedWidth, "the same image must not contribute its width twice");
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void Help_image_should_use_the_source_image_and_control_heights()
    {
        using Avalonia.Media.Imaging.RenderTargetBitmap primary = new(new Avalonia.PixelSize(20, 11), new Avalonia.Vector(96, 96));
        using Avalonia.Media.Imaging.RenderTargetBitmap alternate = new(new Avalonia.PixelSize(18, 35), new Avalonia.Vector(96, 96));
        HelpImageDisplayUserControl help = new() { Image1 = primary, IsExpanded = true };
        const double expandedChrome = 30 + 15; // Source layout uses the visible 15-DIP Hide Help link.
        using AwesomeAssertions.Execution.AssertionScope assertions = new();

        AssertSize(20, 11 + expandedChrome);

        help.Image2 = alternate;
        AssertSize(20, 35 + expandedChrome);

        help.Image1 = null;
        AssertSize(40, 40 + expandedChrome);

        help.IsExpanded = false;
        AssertSize(30, 50);
        StackPanel actions = help.FindControl<StackPanel>("flowLayoutPanel1")!;
        actions.Measure(Avalonia.Size.Infinity);
        actions.DesiredSize.Height.Should().Be(26, "the source information button determines the visible action row");

        void AssertSize(double width, double height)
        {
            help.Measure(Avalonia.Size.Infinity);
            help.Width.Should().Be(width);
            help.MinWidth.Should().Be(width);
            help.DesiredSize.Height.Should().Be(height);
            help.MinHeight.Should().Be(height);
        }
    }

    [AvaloniaTest]
    public void FormMergeBranch_should_fit_its_help_images_when_the_pane_is_toggled()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DontShowHelpImages.Value = false;
        AppSettings.SetBool("HelpIsExpandedMergeBranches", false);
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature");
        module.GetSelectedBranch().Returns("main");
        using FormMergeBranch form = new(commands, "feature");
        HelpImageDisplayUserControl help = form.helpImageDisplayUserControl1;
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            help.IsExpanded.Should().BeFalse();
            double collapsedWindowWidth = form.Width;
            help.FindControl<Button>("buttonShowHelp")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            int expandedWidth = Math.Max(help.Image1!.PixelSize.Width, help.Image2!.PixelSize.Width);
            int expandedHeight = Math.Max(help.Image1.PixelSize.Height, help.Image2.PixelSize.Height) + 30 + 15;
            using AwesomeAssertions.Execution.AssertionScope assertions = new();
            help.IsExpanded.Should().BeTrue();
            help.Height.Should().Be(expandedHeight);
            help.MinHeight.Should().Be(expandedHeight);
            form.Width.Should().Be(collapsedWindowWidth + expandedWidth - 30);

            help.FindControl<Button>("linkLabelHide")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            help.IsExpanded.Should().BeFalse();
            help.Height.Should().Be(50);
            form.Width.Should().Be(collapsedWindowWidth);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Help_image_should_keep_stretching_when_the_window_grows()
    {
        using AppSettingsTestScope settings = new();
        HelpImageDisplayUserControl help = new() { UniqueIsExpandedSettingsId = "StretchProbe", IsExpanded = false };
        Window host = new() { Width = 240, Height = 200, Content = help };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            double before = help.Bounds.Height;
            before.Should().BeGreaterThan(50, "the original Pull pane can grow beyond the help minimum");

            host.Height += 60;
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();

            help.Bounds.Height.Should().Be(before + 60);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void FormMergeBranch_should_load_refs_and_honor_the_default_branch()
    {
        (IGitUICommands commands, IGitModule module) = CreateCommands("main", "feature", "origin/main");
        module.GetSelectedBranch().Returns("main");

        FormMergeBranch form = new(commands, "feature");
        form.Show();

        form.currentBranchLabel.Text.Should().Be("main");
        form.Branches.GetSelectedText().Should().Be("feature");
        form.Branches.BranchesToSelect.Should().HaveCount(3);
        module.Received(1).GetRefs(RefsFilter.Heads | RefsFilter.Remotes | RefsFilter.Tags);
        form.Close();
    }

    [AvaloniaTest]
    public void FormMergeBranch_should_open_the_strategy_reference()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        using FormMergeBranch form = new(commands, "feature");
        form.advanced.IsChecked = true;
        form.NonDefaultMergeStrategy.IsChecked = true;
        form.strategyHelp.IsVisible.Should().BeTrue();
        WinFormsShims.IOsShell previous = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        string url = GitUI.UserManual.UserManual.UrlFor("branches", "advanced-merge-options");
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        try
        {
            form.strategyHelp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = previous;
        }
    }

    [AvaloniaTest]
    public void FormMergeBranch_should_apply_advanced_option_dependencies()
    {
        (IGitUICommands commands, _) = CreateCommands("main", "feature");
        FormMergeBranch form = new(commands, "feature");

        form.advancedPanel.IsVisible.Should().BeFalse();
        form.advanced.IsChecked = true;
        form.advancedPanel.IsVisible.Should().BeTrue();

        form.NonDefaultMergeStrategy.IsChecked = true;
        form._NO_TRANSLATE_mergeStrategy.IsVisible.Should().BeTrue();
        form.strategyHelp.IsVisible.Should().BeTrue();

        form.squash.IsChecked = true;
        form.noFastForward.IsChecked = true;
        form.squash.IsEnabled.Should().BeFalse();
        form.squash.IsChecked.Should().BeFalse();

        form.addMergeMessage.IsChecked = true;
        form.mergeMessage.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormSelectMultipleBranches_should_return_all_selected_refs()
    {
        IReadOnlyList<IGitRef> refs =
        [
            CreateRef("one"),
            CreateRef("two"),
            CreateRef("three"),
        ];
        FormSelectMultipleBranches form = new(refs);

        form.SelectBranch("one");
        form.SelectBranch("three");

        form.GetSelectedBranches().Select(branch => branch.Name)
            .Should().BeEquivalentTo(["one", "three"]);
    }

    [AvaloniaTest]
    public void FormSelectMultipleBranches_should_toggle_checks_without_a_modifier_and_keep_them_when_navigating()
    {
        IReadOnlyList<IGitRef> refs = [CreateRef("one"), CreateRef("two"), CreateRef("three")];
        using FormSelectMultipleBranches form = new(refs);
        form.AcceptButton.Should().BeNull();
        form.FindControl<Button>("okButton")!.IsDefault.Should().BeFalse();
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            ListBox branches = form.FindControl<ListBox>("Branches")!;
            branches.ContainerFromIndex(0)!.Bounds.Height.Should().Be(18);
            ClickRow(2);
            ClickRow(0);
            form.GetSelectedBranches().Should().Equal([refs[0], refs[2]],
                "the source toggles ordinary clicks and returns checked branches in list order");

            form.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
            form.GetSelectedBranches().Should().Equal([refs[0], refs[2]],
                "moving the focus with an arrow key does not change checks");
            form.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
            form.GetSelectedBranches().Should().Equal(refs);
            form.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
            form.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
            form.GetSelectedBranches().Should().Equal(refs[0], refs[2]);
            form.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, keySymbol: " ");
            ClickRow(0);
            form.GetSelectedBranches().Should().Equal([refs[2]],
                "a further ordinary click unchecks the same row");
            ClickRow(0, MouseButton.Right);
            form.GetSelectedBranches().Should().Equal(refs[2]);

            void ClickRow(int index, MouseButton button = MouseButton.Left)
            {
                Control row = branches.ContainerFromIndex(index)!;
                Point point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), form)!.Value;
                form.MouseDown(point, button);
                form.MouseUp(point, button);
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
    public void FormSelectMultipleBranches_should_keep_native_checked_list_row_colors(bool dark)
    {
        IReadOnlyList<IGitRef> refs = [CreateRef("one"), CreateRef("two"), CreateRef("three")];
        using FormSelectMultipleBranches form = new(refs)
        {
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            ListBox branches = form.FindControl<ListBox>("Branches")!;
            ListBoxItem first = (ListBoxItem)branches.ContainerFromIndex(0)!;
            ListBoxItem second = (ListBoxItem)branches.ContainerFromIndex(1)!;
            ContentPresenter firstFace = Face(first);
            ContentPresenter secondFace = Face(second);
            Point firstPoint = first.TranslatePoint(new Rect(first.Bounds.Size).Center, form)!.Value;
            Point secondPoint = second.TranslatePoint(new Rect(second.Bounds.Size).Center, form)!.Value;

            form.MouseMove(firstPoint);
            Dispatcher.UIThread.RunJobs();
            first.IsPointerOver.Should().BeTrue();
            first.IsSelected.Should().BeFalse();
            firstFace.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.A.Should().Be(0);

            form.MouseMove(secondPoint);
            form.MouseDown(secondPoint, MouseButton.Left);
            form.MouseUp(secondPoint, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            second.IsSelected.Should().BeTrue();
            form.GetSelectedBranches().Should().Equal(refs[1]);
            Color selected = Color.Parse(dark ? "#2864B4" : "#0078D7");
            secondFace.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(selected);
            secondFace.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(dark ? Colors.Black : Colors.White);

            form.FindControl<Button>("okButton")!.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            secondFace.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(selected);
            branches.IsEnabled = false;
            Dispatcher.UIThread.RunJobs();
            CheckBox checkedBox = second.FindDescendantOfType<CheckBox>()!;
            CheckBox uncheckedBox = first.FindDescendantOfType<CheckBox>()!;
            checkedBox.IsEffectivelyEnabled.Should().BeFalse();
            uncheckedBox.IsEffectivelyEnabled.Should().BeFalse();
            Border checkedIndicator = checkedBox.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_Indicator");
            Border uncheckedIndicator = uncheckedBox.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_Indicator");
            Avalonia.Controls.Shapes.Path checkGlyph = checkedBox.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(part => part.Name == "PART_CheckGlyph");
            Color checkedFill = Color.Parse(dark ? "#60CDFF" : "#005FB8");
            checkedIndicator.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(checkedFill);
            checkedIndicator.BorderBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(checkedFill);
            checkGlyph.Stroke.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(dark ? Colors.Black : Colors.White);
            uncheckedIndicator.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#242424" : "#F3F3F3"));
            uncheckedIndicator.BorderBrush.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#AAAAAA" : "#626262"));
            secondFace.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#3C3F41" : "#F4F7FC"));
            secondFace.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Color.Parse(dark ? "#969696" : "#6D6D6D"));
            branches.IsEnabled = true;
            Dispatcher.UIThread.RunJobs();
            secondFace.Background.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(selected);
            form.GetSelectedBranches().Should().Equal(refs[1]);
        }
        finally
        {
            form.Close();
        }

        return;

        static ContentPresenter Face(ListBoxItem row) => row.GetVisualDescendants().OfType<ContentPresenter>()
            .Single(presenter => presenter.Name == "PART_ContentPresenter" && ReferenceEquals(presenter.TemplatedParent, row));
    }

    [AvaloniaTest]
    public void FormSelectMultipleBranches_should_keep_anchored_integral_list_and_action_slots()
    {
        using FormSelectMultipleBranches form = new([CreateRef("one"), CreateRef("two"), CreateRef("three")]);
        form.Show();
        try
        {
            ListBox list = form.FindControl<ListBox>("Branches")!;
            Button button = form.FindControl<Button>("okButton")!;
            Dispatcher.UIThread.RunJobs();
            list.IsKeyboardFocusWithin.Should().BeTrue();
            button.IsFocused.Should().BeFalse();
            foreach (double scale in new[] { 1d, 1.25, 1.5, 1d })
            {
                form.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                form.UpdateLayout();
                CheckLayout(scale);
            }

            form.Width += 40;
            form.Height += 70;
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            CheckLayout(1);

            void CheckLayout(double scale)
            {
                Point origin = list.TranslatePoint(default, form)!.Value;
                origin.Should().Be(new Point(12, 32));
                double row = WinFormsGraphicsTextMeasurer.GetFontHeight(list, scale) + (2 * Math.Round(scale, MidpointRounding.AwayFromZero));
                list.ContainerFromIndex(0)!.Bounds.Height.Should().BeApproximately(row / scale, 0.01);
                double clientHeight = (list.Bounds.Height * scale) - 4;
                (clientHeight / row).Should().BeApproximately(Math.Round(clientHeight / row), 0.001);
                double slot = (form.ClientSize.Height - 86) * scale;
                list.Bounds.Height.Should().BeApproximately(NativeIntegralListLayout.GetIntegralHeight(Math.Round(slot) - (4 * (scale - 1)), row, 4) / scale, 0.01);
                Point action = button.TranslatePoint(default, form)!.Value;
                action.X.Should().BeApproximately(form.ClientSize.Width - 87, 0.01);
                action.Y.Should().BeApproximately(form.ClientSize.Height - 29, 0.01);
                button.Bounds.Size.Should().Be(new Size(75, 23));
            }
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(350, false)]
    [TestCase(351, true)]
    public void FormSelectMultipleBranches_should_wrap_into_columns_above_the_original_threshold(int count, bool multiColumn)
    {
        IReadOnlyList<IGitRef> refs = Enumerable.Range(0, count).Select(i => CreateRef($"branch-{i:D3}")).ToArray();
        using FormSelectMultipleBranches form = new(refs);
        try
        {
            form.Show();
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            ListBox branches = form.FindControl<ListBox>("Branches")!;
            Control first = branches.ContainerFromIndex(0)!;
            Control? nextColumn = branches.GetRealizedContainers().FirstOrDefault(row => row.Bounds.X > first.Bounds.X);
            if (multiColumn)
            {
                nextColumn.Should().NotBeNull();
                nextColumn!.Bounds.X.Should().Be(first.Bounds.X + 250);
                nextColumn.Bounds.Y.Should().Be(first.Bounds.Y);
                branches.Scroll!.Extent.Width.Should().BeGreaterThan(branches.Scroll.Viewport.Width);
            }
            else
            {
                nextColumn.Should().BeNull();
                branches.Scroll!.Extent.Height.Should().BeGreaterThan(branches.Scroll.Viewport.Height);
            }

            form.SelectBranch(refs[^1].Name);
            branches.ScrollIntoView(count - 1);
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();
            Control last = branches.ContainerFromIndex(count - 1)!;
            last.FindDescendantOfType<CheckBox>()!.IsChecked.Should().BeTrue(
                "an offscreen branch checked by name keeps its check when brought into view");
            form.GetSelectedBranches().Should().Equal(refs[^1]);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("refs/heads/feature")]
    [TestCase("refs/tags/feature")]
    public async Task FormMergeBranch_should_merge_the_selected_row_when_a_branch_and_tag_share_a_name(string selectedRef)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontCommitMerge.Value = false;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        ObjectId originalHead = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("tag feature").Should().BeTrue();
        ObjectId expected = selectedRef == "refs/heads/feature" ? featureId : originalHead;
        using FormMergeBranch form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);
        try
        {
            form.Show();
            ComboBox branches = form.Branches.FindControl<ComboBox>("branches")!;
            branches.SelectedItem = branches.Items.Cast<IGitRef>().Single(reference => reference.CompleteName == selectedRef);
            await WaitUntilAsync(() => form.Branches.GetSelectedText() == selectedRef);

            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !form.IsVisible);

            module.GetCurrentCheckout().Should().Be(expected);
            module.RevParse("refs/tags/feature").Should().Be(originalHead);
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormMergeBranch_should_pass_the_short_upstream_name_when_a_tag_shares_it()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontCommitMerge.Value = false;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        ObjectId originalHead = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        module.GitExecutable.RunCommand("remote add origin .").Should().BeTrue();
        module.GitExecutable.RunCommand($"update-ref refs/remotes/origin/feature {featureId}").Should().BeTrue();
        module.GitExecutable.RunCommand("tag origin/feature").Should().BeTrue();
        module.SetSetting("branch.main.remote", "origin");
        module.SetSetting("branch.main.merge", "refs/heads/feature");
        module.GitExecutable.GetOutput("rev-parse --symbolic-full-name @{upstream}").Trim()
            .Should().Be("refs/remotes/origin/feature");

        using FormMergeBranch form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);
        form.Show();
        form.Branches.BranchesToSelect!.Where(reference => reference.Name == "origin/feature").Should().HaveCount(2);
        form.Branches.GetSelectedText().Should().Be("origin/feature");
        module.RevParse("origin/feature").Should().Be(originalHead);

        form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !form.IsVisible);

        module.GetCurrentCheckout().Should().Be(originalHead);
        module.RevParse("refs/tags/origin/feature").Should().Be(originalHead);
        scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
    }

    [AvaloniaTest]
    public async Task FormMergeBranch_should_pass_the_short_upstream_name_when_the_tracking_ref_is_missing()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontCommitMerge.Value = false;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        module.GitExecutable.RunCommand("remote add origin .").Should().BeTrue();
        module.GitExecutable.RunCommand($"tag origin/feature {featureId}").Should().BeTrue();
        module.SetSetting("branch.main.remote", "origin");
        module.SetSetting("branch.main.merge", "refs/heads/feature");

        using FormMergeBranch form = new(new GitUICommands(_serviceContainer, module), defaultBranch: null);

        form.Show();
        form.Branches.GetSelectedText().Should().Be("origin/feature");
        form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => !form.IsVisible);

        module.GetCurrentCheckout().Should().Be(featureId);
        scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Saving_effective_merge_settings_should_keep_the_process_dialog_preference(bool autoSave)
    {
        using AppSettingsTestScope settings = new(autoSave);
        AppSettings.CloseProcessDialog.Value = true;
        GitModule module = CreateRepositoryWithFeatureBranch(out _);
        module.GetEffectiveSettings().Detached().NoFastForwardMerge = true;

        // Force the save and reload that can fall between a rejected merge and the next attempt.
        GitExtSettingsCache global = module.EffectiveSettings.LowerPriority!.LowerPriority!.SettingsCache;
        global.Save();
        AppSettings.SettingsContainer.SettingsCache.Load();

        AppSettings.CloseProcessDialog.Value.Should().BeTrue();
        AppSettings.SettingsContainer.Detached().NoFastForwardMerge.Should().BeTrue();
        global.Should().BeSameAs(AppSettings.SettingsContainer.SettingsCache);
    }

    [AvaloniaTest]
    public async Task FormMergeBranch_should_keep_the_existing_merge_message_after_a_rejected_command()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontCommitMerge.Value = false;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        module.GitExecutable.GetOutput("var GIT_EDITOR").Trim().Should().Be("true");
        ObjectId originalHead = module.GetCurrentCheckout();
        string messagePath = Path.Combine(module.WorkingDirGitDir, "MERGE_MSG");
        string lockPath = Path.Combine(module.WorkingDirGitDir, "index.lock");
        File.Exists(Path.Combine(module.WorkingDirGitDir, "index")).Should().BeTrue();
        const string previousMessage = "The existing draft";
        const string newMessage = "The message from this merge";
        File.WriteAllText(messagePath, previousMessage);

        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes);

        using FormMergeBranch form = new(new GitUICommands(_serviceContainer, module), "feature");
        try
        {
            form.Show();
            form.FindControl<RadioButton>("noFastForward")!.IsChecked = true;
            form.FindControl<CheckBox>("addMergeMessage")!.IsChecked = true;
            TextBox message = form.FindControl<TextBox>("mergeMessage")!;
            message.Text = newMessage;
            File.WriteAllText(lockPath, string.Empty);
            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => processes.Count == 1 && form.Ok.IsEnabled);

            processes[0].ErrorOccurred().Should().BeTrue();
            processes[0].GetOutputString().Should().Contain("index.lock");
            File.ReadAllText(messagePath).Should().Be(previousMessage);
            Directory.EnumerateDirectories(module.WorkingDirGitDir, ".gitextensions-*").Should().BeEmpty();
            message.Text.Should().Be(newMessage);
            module.GetCurrentCheckout().Should().Be(originalHead);
            form.IsVisible.Should().BeTrue();
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge);

            File.Delete(lockPath);
            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !form.IsVisible);
            module.GetCurrentCheckout().Should().NotBe(originalHead).And.NotBe(featureId);
            module.GitExecutable.GetOutput("log -1 --format=%s").Trim().Should().Be(newMessage);
            Directory.EnumerateDirectories(module.WorkingDirGitDir, ".gitextensions-*").Should().BeEmpty();
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
        }
        finally
        {
            File.Delete(lockPath);
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public async Task FormMergeBranch_should_keep_the_confirmed_input_while_the_native_dialog_reenters(bool closeBeforeGit)
    {
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.DontCommitMerge.Value = false;
        GitModule module = CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        module.GitExecutable.RunCommand("config --local core.editor true").Should().BeTrue();
        ObjectId originalHead = module.GetCurrentCheckout();
        IScriptsRunner scripts = Substitute.For<IScriptsRunner>();
        _serviceContainer.RemoveService(typeof(IScriptsRunner));
        _serviceContainer.AddService(typeof(IScriptsRunner), scripts);
        using FormMergeBranch form = new(new GitUICommands(_serviceContainer, module), "feature");
        List<FormProcess> processes = [];
        using IDisposable opened = CaptureProcessDialogs(processes);
        List<ScriptEvent> events = [];
        scripts.RunEventScripts(Arg.Any<ScriptEvent>(), form).Returns(call =>
        {
            ScriptEvent scriptEvent = call.Arg<ScriptEvent>();
            events.Add(scriptEvent);
            if (events.Count == 1 && scriptEvent == ScriptEvent.BeforeMerge)
            {
                if (closeBeforeGit)
                {
                    form.Close();
                }
                else
                {
                    form.Branches.SetSelectedText(module.GetSelectedBranch());
                    form.mergeMessage.Text = "New draft";
                    form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }

            return true;
        });

        try
        {
            form.Show();
            await WaitUntilAsync(() => form.Branches.GetSelectedText() == "feature");
            form.advanced.IsChecked = true;
            form.noFastForward.IsChecked = true;
            form.addMergeMessage.IsChecked = true;
            const string originalMessage = "Confirmed merge message";
            form.mergeMessage.Text = originalMessage;
            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => !form.IsVisible || form.Ok.IsEnabled);

            if (closeBeforeGit)
            {
                processes.Should().BeEmpty();
                module.GetCurrentCheckout().Should().Be(originalHead);
                events.Should().Equal(ScriptEvent.BeforeMerge);
            }
            else
            {
                FormProcess merge = processes.Should().ContainSingle().Subject;
                merge.ErrorOccurred().Should().BeFalse(merge.GetOutputString());
                module.GetCurrentCheckout().Should().NotBe(originalHead).And.NotBe(featureId);
                module.GitExecutable.GetOutput("log -1 --format=%s").Trim().Should().Be(originalMessage);
                File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt")).Should().Contain("feature line");
                events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
            }

            Directory.EnumerateDirectories(module.WorkingDirGitDir, ".gitextensions-*").Should().BeEmpty();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task FormMergeBranch_should_fast_forward_a_real_repository()
    {
        AppSettings.CloseProcessDialog.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithFeatureBranch(out ObjectId featureId);
        GitUICommands commands = new(_serviceContainer, module);
        FormMergeBranch form = new(commands, "feature");
        try
        {
            form.Show();
            await WaitUntilAsync(() => form.Branches.GetSelectedText() == "feature");

            form.CaptureRenderedFrame().Should().NotBeNull("the ready-to-merge dialog should render headlessly");
            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible && module.GetCurrentCheckout() == featureId);

            File.ReadAllText(Path.Combine(_workingDirectory, "tracked.txt"))
                .Should().Contain("feature line");
            module.InTheMiddleOfConflictedMerge().Should().BeFalse();
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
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
    [TestCase(false, null, true)]
    [TestCase(false, "A prepared squash message", true)]
    [TestCase(true, "A prepared squash message", true)]
    [TestCase(false, null, false)]
    public async Task FormMergeBranch_should_offer_to_commit_only_a_changed_squash_with_commit_enabled(bool noCommit, string? message, bool changes)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CloseProcessDialog.Value = true;
        AppSettings.UseFormCommitMessage.Value = true;
        TestScriptEventRecorder scriptEvents = TestScriptEventRecorder.Install(_serviceContainer);
        GitModule module = CreateRepositoryWithFeatureBranch(out _);
        ObjectId before = module.GetCurrentCheckout();
        string mergeBranch = changes ? "feature" : "up-to-date";
        if (!changes)
        {
            module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { mergeBranch }).Should().BeTrue();
        }

        GitUICommands commands = new(_serviceContainer, module);
        using FormMergeBranch form = new(commands, mergeBranch);
        FormCommit? commit = null;
        Exception? observationFailure = null;
        List<ScriptEvent> observedScriptEvents = [];
        string? observedMessage = null;
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string originalExecutablePath = settingsAccessor.ApplicationExecutablePath;
        using IDisposable observer = Window.WindowOpenedEvent.AddClassHandler<FormCommit>((window, _) =>
        {
            commit = window;
            Dispatcher.UIThread.Post(() => ThreadHelper.FileAndForget(async () =>
            {
                try
                {
                    observedScriptEvents.AddRange(scriptEvents.Events);
                    if (message is not null)
                    {
                        EditNetSpell editor = window.FindControl<EditNetSpell>("Message")!;
                        await WaitUntilAsync(() => editor.Text == message);
                        observedMessage = editor.Text;
                    }
                }
                catch (Exception ex)
                {
                    observationFailure = ex;
                }
                finally
                {
                    window.Close();
                }
            }));
        });
        try
        {
            settingsAccessor.ApplicationExecutablePath = Path.Combine(TestContext.CurrentContext.WorkDirectory, "GitExtensions.Avalonia.exe");
            form.Show();
            await WaitUntilAsync(() => form.Branches.GetSelectedText() == mergeBranch);
            form.advanced.IsChecked = true;
            form.squash.IsChecked = true;
            form.noCommit.IsChecked = noCommit;
            form.addMergeMessage.IsChecked = message is not null;
            form.mergeMessage.Text = message;
            form.Ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await WaitUntilAsync(() => !form.IsVisible);

            observationFailure.Should().BeNull();
            module.GetCurrentCheckout().Should().Be(before);
            module.GitExecutable.GetOutput("diff --cached --name-only").Trim().Should().Be(changes ? "tracked.txt" : string.Empty);
            module.InTheMiddleOfConflictedMerge().Should().BeFalse();
            scriptEvents.Events.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
            if (noCommit || !changes)
            {
                commit.Should().BeNull();
            }
            else
            {
                commit.Should().NotBeNull();
                observedScriptEvents.Should().Equal(ScriptEvent.BeforeMerge, ScriptEvent.AfterMerge);
                observedMessage.Should().Be(message);
            }
        }
        finally
        {
            try
            {
                if (commit is not null)
                {
                    commit.Close();
                    await commit.WaitForClosePersistenceAsync();
                }

                form.Close();
            }
            finally
            {
                settingsAccessor.ApplicationExecutablePath = originalExecutablePath;
            }
        }
    }

    private (IGitUICommands Commands, IGitModule Module) CreateCommands(params string[] refNames)
    {
        IConfigValueStore configValueStore = Substitute.For<IConfigValueStore>();
        SettingsSource settingsSource = new SettingsSource<IConfigValueStore>(configValueStore);
        IReadOnlyList<IGitRef> refs = refNames.Select(CreateRef).ToList();

        IGitModule module = Substitute.For<IGitModule>();
        module.WorkingDir.Returns(_workingDirectory);
        module.WorkingDirGitDir.Returns(Path.Combine(_workingDirectory, ".git"));
        module.CommitEncoding.Returns(Encoding.UTF8);
        module.GetEffectiveSettings().Returns(settingsSource);
        module.GetRefs(Arg.Any<RefsFilter>()).Returns(refs);
        module.GetRemoteBranch(Arg.Any<string>()).Returns(string.Empty);

        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        commands.RepoChangedNotifier.Returns(Substitute.For<ILockableNotifier>());
        commands.GetService(typeof(IScriptsRunner)).Returns(new TestScriptEventRecorder());
        return (commands, module);
    }

    private GitModule CreateRepositoryWithFeatureBranch(out ObjectId featureId)
    {
        GitModule module = new(_serviceContainer.GetRequiredService<IGitExecutorProvider>(), _workingDirectory);
        module.GitExecutable.RunCommand(new GitArgumentBuilder("init") { "--quiet" });
        module.SetSetting("user.name", "Avalonia Test");
        module.SetSetting("user.email", "avalonia@example.com");

        string trackedFile = Path.Combine(_workingDirectory, "tracked.txt");
        File.WriteAllText(trackedFile, "initial line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "initial" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("branch") { "-M", "main" });

        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "-b", "feature" });
        File.AppendAllText(trackedFile, "feature line\n");
        module.GitExecutable.RunCommand(new GitArgumentBuilder("add") { "--", "tracked.txt" });
        module.GitExecutable.RunCommand(new GitArgumentBuilder("commit") { "--quiet", "-m", "feature" });
        featureId = module.GetCurrentCheckout();
        module.GitExecutable.RunCommand(new GitArgumentBuilder("checkout") { "--quiet", "main" });
        return module;
    }

    private static IGitRef CreateRef(string name)
    {
        IGitRef gitRef = Substitute.For<IGitRef>();
        gitRef.Name.Returns(name);
        return gitRef;
    }

    private static IDisposable CaptureProcessDialogs(List<FormProcess> processes)
        => Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window is FormProcess process)
            {
                processes.Add(process);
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.Elapsed < TimeSpan.FromSeconds(15))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        condition().Should().BeTrue("the merge dialog operation should complete before the timeout");
    }
}
