using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommonTestUtils;
using GitCommands;
using GitCommands.DiffMergeTools;
using GitCommands.ExternalLinks;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Avatars;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.CommandsDialogs.SettingsDialog.RevisionLinks;
using GitUI.Compat;
using GitUI.ConsoleEmulation;
using GitUI.Hotkey;
using GitUI.ScriptsEngine;
using GitUI.UserControls.Settings;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

[TestFixture]
public sealed class SettingsDialogTests
{
    [SetUp]
    public void SetUp()
    {
        GitUI.ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    [TestCase("plink.exe")]
    [TestCase("TortoisePlink.exe")]
    public void AutoFindPuttyPaths_should_find_all_three_tools_and_keep_an_existing_path(string client)
    {
        using GitModuleTestHelper repository = new("putty-tools");
        string directory = repository.Module.WorkingDir;
        string existing = Path.Join(directory, "custom.exe");
        string plink = Path.Join(directory, client);
        string pageant = Path.Join(directory, "pageant.exe");
        File.WriteAllText(existing, string.Empty);
        File.WriteAllText(plink, string.Empty);
        SshSettingsPage page = new();
        page.FindControl<TextBox>("PuttygenPath")!.Text = existing;

        AutoFindPuttyPathsInDir(page, directory).Should().BeFalse();
        File.WriteAllText(pageant, string.Empty);
        AutoFindPuttyPathsInDir(page, directory).Should().BeTrue();

        page.FindControl<TextBox>("PlinkPath")!.Text.Should().Be(plink);
        page.FindControl<TextBox>("PuttygenPath")!.Text.Should().Be(existing);
        page.FindControl<TextBox>("PageantPath")!.Text.Should().Be(pageant);
    }

    // parity-scaffolding: run directory discovery without relying on the Windows installer registry.
    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern bool AutoFindPuttyPathsInDir(SshSettingsPage page, string directory);

    [AvaloniaTest]
    [Platform("Linux")]
    public void AutoFindPuttyPaths_should_leave_the_paths_empty_without_a_Windows_installation()
    {
        SshSettingsPage page = new();
        page.AutoFindPuttyPaths().Should().BeFalse();
        page.FindControl<TextBox>("PlinkPath")!.Text.Should().BeNullOrEmpty();
        page.FindControl<TextBox>("PuttygenPath")!.Text.Should().BeNullOrEmpty();
        page.FindControl<TextBox>("PageantPath")!.Text.Should().BeNullOrEmpty();
    }

    [AvaloniaTest]
    public void FormBrowse_should_expose_the_live_settings_toolbar_action()
    {
        using FormBrowse form = new();

        IconButton settings = form.FindControl<IconButton>("EditSettings")
            ?? throw new InvalidOperationException("Settings toolbar button was not created.");
        settings.Content.Should().BeNull("the source Settings command is image-only");
        settings.Icon.Should().NotBeNull();
        ToolTip.GetTip(settings).Should().Be("Settings");
        settings.IsVisible.Should().BeTrue();
    }

    [AvaloniaTest]
    public void FormSettings_should_register_the_complete_checklist_and_its_ssh_repair_page()
    {
        using FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        ChecklistSettingsPage checklist = accessor.SettingsTreeView.SettingsPages
            .OfType<ChecklistSettingsPage>()
            .Single();
        SshSettingsPage ssh = accessor.SettingsTreeView.SettingsPages
            .OfType<SshSettingsPage>()
            .Single();

        checklist.SshSettingsPage.Should().BeSameAs(ssh);
        string[] originalStatusNames =
        [
            "GitFound",
            "UserNameSet",
            "MergeTool",
            "DiffTool",
            "ShellExtensionsRegistered",
            "GitBinFound",
            "GitExtensionsInstall",
            "SshConfig",
            "translationConfig",
            "GcmDetected",
        ];
        originalStatusNames.All(name => checklist.FindControl<Button>(name) is not null)
            .Should().BeTrue();
        originalStatusNames
            .Select(name => name == "GcmDetected" ? "GcmDetectedFix" : $"{name}_Fix")
            .All(name => checklist.FindControl<Button>(name) is not null)
            .Should().BeTrue();

        ITranslation translation = Substitute.For<ITranslation>();
        ssh.AddTranslationItems(translation);
        translation.Received(1).AddTranslationItem(
            nameof(SshSettingsPage),
            "label18",
            "Text",
            Arg.Is<string>(text => text.StartsWith("OpenSSH is a commandline tool.", StringComparison.Ordinal)));
        translation.Received(1).AddTranslationItem(
            nameof(SshSettingsPage),
            "PlinkBrowse",
            "Text",
            "Browse");
    }

    [AvaloniaTest]
    [Platform("Linux")]
    public void Flatpak_checklist_should_accept_bundled_Git_without_an_override()
    {
        if (!GitExtensions.Platform.AppPlatform.IsFlatpak)
        {
            Assert.Ignore("Requires the installed Flatpak.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.GitCommandValue = string.Empty;
        AppSettings.GitCommand.Should().Be("git");
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        using ChecklistSettingsPage checklist = SettingsPageBase.Create<ChecklistSettingsPage>(host, EmptyServiceProvider.Instance);
        CheckGitCmdValid(checklist).Should().BeTrue();
        Button status = checklist.FindControl<Button>("GitFound")!;
        status.Content.Should().Be("Git 2.56.1 is found on your computer.");
        status.Classes.Should().Contain("gitextensions-setting-valid");
        checklist.FindControl<Button>("GitFound_Fix")!.IsVisible.Should().BeFalse();
    }

    // parity-scaffolding: isolate the installed Git check from unrelated desktop configuration.
    [UnsafeAccessor(UnsafeAccessorKind.Method)]
    private static extern bool CheckGitCmdValid(ChecklistSettingsPage page);

    [AvaloniaTest]
    public void Checklist_repairs_should_route_unconfigured_identity_and_diff_tools_to_global_settings()
    {
        TestHost host = new();
        ChecklistSettingsPage checklist = SettingsPageBase.Create<ChecklistSettingsPage>(
            host,
            EmptyServiceProvider.Instance);

        checklist.FindControl<Button>("UserNameSet_Fix")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checklist.FindControl<Button>("MergeTool_Fix")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        checklist.FindControl<Button>("DiffTool_Fix")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        host.GotoPages.Should().HaveCount(3);
        host.GotoPages.Should().OnlyContain(reference => reference.Equals(GitConfigSettingsPage.GetPageReference()));
    }

    [AvaloniaTest]
    public void FormSettings_should_host_the_checklist_root_and_preserve_dialog_chrome()
    {
        FormSettings form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
            SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
            header.GetTestAccessor().Page.Should().BeOfType<ChecklistSettingsPage>();
            accessor.OkButton.IsDefault.Should().BeTrue();
            accessor.CancelButton.Content.Should().Be("Cancel");
            accessor.InstantSaveNotice.IsVisible.Should().BeTrue();
            form.Title.Should().Be("Settings - Checklist");
            form.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Settings_header_should_size_its_global_source_row_before_the_font_group_at_each_scale()
    {
        AppearanceFontsSettingsPage page = new();
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        page.LoadSettings();
        Window window = new() { Width = 1140, Height = 670, Content = header };
        try
        {
            window.Show();
            foreach (double scale in new[] { 1.0, 1.5, 1.0 })
            {
                window.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                RadioButton global = header.FindControl<RadioButton>("GlobalRB")!;
                Border line = header.FindControl<Border>("linePanel")!;
                ContentControl settingsPage = header.FindControl<ContentControl>("settingsPagePanel")!;
                GroupBox fonts = page.FindControl<GroupBox>("gbFonts")!;
                double lineY = line.TranslatePoint(default, header)!.Value.Y * scale;
                double pageY = settingsPage.TranslatePoint(default, header)!.Value.Y * scale;
                (global.TranslatePoint(default, header)!.Value.Y * scale).Should().BeApproximately(16, 0.5);
                (line.Bounds.Height * scale).Should().BeApproximately(4, 0.01);
                lineY.Should().BeApproximately(28 + (global.Bounds.Height * scale), 0.5);
                pageY.Should().BeApproximately(lineY + 15, 0.5);
                (fonts.TranslatePoint(default, header)!.Value.Y * scale).Should().BeApproximately(pageY + (8 * scale), 0.5);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_preserve_the_native_96_dpi_settings_shell_geometry()
    {
        FormSettings form = new();
        form.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
            form.ClientSize.Should().Be(new Avalonia.Size(958, 746));
            // The two-line notice grows with the embedded 8.5 pt Open Sans line height.
            const double NoticeHeight = 30.867838541666664;
            const double PageHeight = 716 - NoticeHeight;
            accessor.InstantSaveNotice.Bounds.Height.Should().Be(NoticeHeight);
            accessor.SettingsTreeView.Bounds.Should().Be(new Avalonia.Rect(3, 3, 194, PageHeight));

            ContentControl pageHost = form.FindControl<ContentControl>("panelCurrentSettingsPage")!;
            pageHost.Bounds.Should().Be(new Avalonia.Rect(203, 3, 736, PageHeight));
            Grid footer = form.FindControl<Grid>("flowLayoutPanel4")!;
            footer.Bounds.Height.Should().Be(NoticeHeight + 2);
            footer.Bounds.Right.Should().Be(939);
            Avalonia.Point buttonOrigin = accessor.OkButton.TranslatePoint(default, footer)!.Value;
            accessor.InstantSaveNotice.Bounds.Right.Should().BeLessThanOrEqualTo(buttonOrigin.X);

            SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
            header.FindControl<Grid>("HeaderPanel")!.Bounds.Should().Be(new Avalonia.Rect(0, 0, 736, 58));
            header.FindControl<Border>("linePanel")!.Bounds.Should().Be(new Avalonia.Rect(3, 43, 730, 4));
            header.FindControl<ContentControl>("settingsPagePanel")!.Bounds.Should().Be(new Avalonia.Rect(0, 58, 736, PageHeight - 62));

            ChecklistSettingsPage checklist = header.GetTestAccessor().Page.Should().BeOfType<ChecklistSettingsPage>().Subject;
            checklist.FindControl<TextBlock>("label11")!.Bounds.Height.Should().Be(23);
            Button gitStatus = checklist.FindControl<Button>("GitFound")!;
            Button gitRepair = checklist.FindControl<Button>("GitFound_Fix")!;
            gitStatus.IsVisible = true;
            gitRepair.IsVisible = true;
            Dispatcher.UIThread.RunJobs();
            gitStatus.Bounds.Width.Should().Be(615);
            gitRepair.Bounds.Size.Should().Be(new Avalonia.Size(85, 30));
            checklist.FindControl<Button>("Rescan")!.Bounds.Size.Should().Be(new Avalonia.Size(150, 30));
            checklist.FindControl<Button>("Rescan")!.GetVisualDescendants().OfType<Border>().Should().ContainSingle(border => border.Name == "PART_NativeButtonChrome");

            Button rescan = checklist.FindControl<Button>("Rescan")!;
            rescan.Content = "Save all current settings and scan again";
            gitRepair.Content = "Repair this installation";
            gitStatus.Content = string.Concat(Enumerable.Repeat("Extended translated status message ", 10));
            TextBlock source = header.FindControl<TextBlock>("label1")!;
            source.FontSize = 16;
            TextBlock navigation = accessor.SettingsTreeView.GetVisualDescendants().OfType<TextBlock>().First(block => block.Text == "Git Extensions");
            navigation.Text = "Git Extensions with a longer translated page title";
            form.Width = 1400;
            Dispatcher.UIThread.RunJobs();
            source.Bounds.Height.Should().BeGreaterThanOrEqualTo(source.TextLayout.Height);
            rescan.Bounds.Width.Should().BeGreaterThan(150);
            gitRepair.Bounds.Width.Should().BeGreaterThan(85);
            gitStatus.Bounds.Height.Should().BeGreaterThan(30);
            gitRepair.TranslatePoint(default, checklist)!.Value.X.Should()
                .BeLessThanOrEqualTo(checklist.Bounds.Width - gitRepair.Bounds.Width);
            accessor.SettingsTreeView.Bounds.Width.Should().BeGreaterThan(194);
            navigation.TranslatePoint(default, accessor.SettingsTreeView)!.Value.X.Should()
                .BeLessThanOrEqualTo(accessor.SettingsTreeView.Bounds.Width - navigation.TextLayout.Width);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void Settings_tree_should_preserve_the_designer_search_and_tree_spacing()
    {
        SettingsTreeViewUserControl tree = new();
        Window window = new() { Content = tree, Width = 200, Height = 220 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            TextBox search = tree.FindControl<TextBox>("textBoxFind")!;
            TreeView pages = tree.FindControl<TreeView>("treeView1")!;
            search.Bounds.Should().Be(new Avalonia.Rect(0, 8, 200, 23));
            pages.Bounds.Should().Be(new Avalonia.Rect(0, 39, 200, 181));
            pages.BorderThickness.Should().Be(new Thickness(1));
            pages.TryFindResource("GitExtensionsWindowBackgroundBrush", pages.ActualThemeVariant, out object? background).Should().BeTrue();
            pages.Background.Should().BeSameAs(background);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Settings_tree_should_hot_track_the_icon_and_label_and_keep_selection_when_focus_leaves(bool dark)
    {
        SettingsTreeViewUserControl control = new();
        TestPage group = new("General");
        control.AddSettingsPage(group, parentPageReference: null, icon: GitUI.Properties.Images.Settings);
        control.AddSettingsPage(new TestPage("Details"), group.PageReference, icon: null);
        TreeView tree = control.FindControl<TreeView>("treeView1")!;
        TreeViewItem parent = (TreeViewItem)tree.Items[0]!;
        TreeViewItem child = (TreeViewItem)parent.Items[0]!;
        Window window = new()
        {
            Content = control,
            Width = 300,
            Height = 250,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        try
        {
            window.Show();
            parent.IsExpanded = true;
            tree.SelectedItem = null;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Border parentBorder = SelectionBorder(parent);
            Border childBorder = SelectionBorder(child);
            StackPanel header = (StackPanel)parent.Header!;
            NativeTreeTextBlock caption = header.Children.OfType<NativeTreeTextBlock>().Single();
            caption.Padding.Should().Be(new Thickness(2, 0));
            Point label = Center(caption);
            NativeTreeExpander arrow = parent.GetVisualDescendants().OfType<NativeTreeExpander>()
                .Single(toggle => toggle.TemplatedParent == parent);
            ISolidColorBrush hot = Brush("GitExtensionsNativeTreeHotBackgroundBrush");
            hot.Color.Should().Be(Color.Parse(dark ? "#4D4D4D" : "#E5F3FF"));

            Move(Center(header.Children.OfType<Image>().Single()));
            parentBorder.Background.Should().BeSameAs(hot);
            Move(label);
            parentBorder.Background.Should().BeSameAs(hot);
            Move(Center(arrow));
            arrow.IsPointerOver.Should().BeTrue();
            AssertClear(parentBorder);
            Move(new Point(tree.TranslatePoint(new Point(tree.Bounds.Width - 32, 0), window)!.Value.X, label.Y));
            AssertClear(parentBorder);
            Move(Center((Control)child.Header!));
            childBorder.Background.Should().BeSameAs(hot);
            AssertClear(parentBorder);

            Move(label);
            window.MouseDown(label, MouseButton.Left);
            window.MouseUp(label, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            tree.SelectedItem.Should().BeSameAs(parent);
            tree.IsKeyboardFocusWithin.Should().BeTrue();
            parentBorder.Background.Should().BeSameAs(Brush("GitExtensionsNativeTreeSelectedHotBackgroundBrush"));
            parentBorder.BorderBrush.Should().BeSameAs(Brush("GitExtensionsNativeTreeSelectedHotBorderBrush"));
            Brush("GitExtensionsNativeTreeSelectedHotBorderBrush").Color.Should().Be(Color.Parse(dark ? "#C3C3C3" : "#000000"));
            Brush("GitExtensionsNativeTreeSelectedHotBackgroundBrush").Color.Should().Be(Color.Parse(dark ? "#505050" : "#CCE8FF"));
            caption.TextDecorations.Should().BeNullOrEmpty();
            Move(Center(arrow));
            parentBorder.Background.Should().BeSameAs(Brush("GitExtensionsNativeTreeSelectionBackgroundBrush"));
            parentBorder.BorderBrush.Should().BeSameAs(Brush("GitExtensionsNativeTreeSelectionBorderBrush"));
            AssertClear(childBorder);
            control.FindControl<TextBox>("textBoxFind")!.Focus().Should().BeTrue();
            Dispatcher.UIThread.RunJobs();
            tree.SelectedItem.Should().BeSameAs(parent);
            parentBorder.Background.Should().BeSameAs(Brush("GitExtensionsNativeTreeInactiveSelectionBackgroundBrush"));
        }
        finally
        {
            window.Close();
        }

        static Border SelectionBorder(TreeViewItem item) => item.GetVisualDescendants().OfType<Border>()
            .Single(border => border.TemplatedParent == item && border.Name == "PART_NativeSelectionBorder");

        static void AssertClear(Border border) => (border.Background is null or ISolidColorBrush { Color.A: 0 }).Should().BeTrue();

        Point Center(Control target) => target.TranslatePoint(new Avalonia.Rect(target.Bounds.Size).Center, window)!.Value;

        void Move(Point point)
        {
            window.MouseMove(point, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        ISolidColorBrush Brush(string key)
        {
            tree.TryFindResource(key, tree.ActualThemeVariant, out object? resource).Should().BeTrue();
            return resource.Should().BeAssignableTo<ISolidColorBrush>().Which;
        }
    }

    [AvaloniaTest]
    public void Settings_tree_search_should_follow_tree_order_through_collapsed_pages()
    {
        SettingsTreeViewUserControl control = new();
        TestPage firstRoot = new("First group");
        TestPage secondRoot = new("Matching second root");
        TestPage child = new("Matching first child");
        control.AddSettingsPage(firstRoot, parentPageReference: null, icon: null);
        control.AddSettingsPage(secondRoot, parentPageReference: null, icon: null);
        control.AddSettingsPage(child, firstRoot.PageReference, icon: null);
        TreeView tree = control.FindControl<TreeView>("treeView1")!;
        TreeViewItem group = (TreeViewItem)tree.Items[0]!;
        TreeViewItem childNode = (TreeViewItem)group.Items[0]!;
        TreeViewItem secondNode = (TreeViewItem)tree.Items[1]!;
        Window window = new() { Content = control, Width = 300, Height = 250 };
        try
        {
            window.Show();
            group.IsExpanded = false;
            tree.SelectedItem = null;
            Dispatcher.UIThread.RunJobs();
            TextBox search = control.FindControl<TextBox>("textBoxFind")!;
            search.Focus().Should().BeTrue();
            search.Text = "Matching";
            Dispatcher.UIThread.RunJobs();
            group.IsExpanded.Should().BeTrue();
            ControlAutomationPeer.CreatePeerForElement(group)!.GetName().Should().Be("First group");
            ControlAutomationPeer.CreatePeerForElement(childNode)!.GetName().Should().Be("Matching first child");
            childNode.Classes.Should().Contain("settings-search-match");
            secondNode.Classes.Should().Contain("settings-search-match");

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            tree.SelectedItem.Should().BeSameAs(childNode);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            tree.SelectedItem.Should().BeSameAs(secondNode);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            tree.SelectedItem.Should().BeSameAs(childNode);

            search.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            childNode.Classes.Should().NotContain("settings-search-match");
            secondNode.Classes.Should().NotContain("settings-search-match");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_apply_discard_and_cancel_through_the_original_page_lifecycle()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        TestPage page = new("Lifecycle");
        accessor.SettingsTreeView.AddSettingsPage(page, parentPageReference: null, icon: null);
        form.GotoPage(page.PageReference);

        accessor.DiscardButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        accessor.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        page.LoadCount.Should().Be(1);
        page.SaveCount.Should().Be(1);

        form.Show();
        accessor.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        page.SaveCount.Should().Be(1, "Cancel must discard deferred page edits without saving them");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void FormSettings_should_use_the_save_notice_of_the_latest_page_after_reentrant_navigation(bool latestSavesImmediately)
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("settings-navigation");
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(repository.Module);
        using FormSettings form = new(commands);
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        TestPage latest = new("Latest settings") { IsInstantSavePage = latestSavesImmediately };
        TestPage initial = new("Initial settings")
        {
            IsInstantSavePage = !latestSavesImmediately,
            WhenShown = () => form.GotoPage(latest.PageReference),
        };
        accessor.SettingsTreeView.AddSettingsPage(initial, parentPageReference: null, icon: null);
        accessor.SettingsTreeView.AddSettingsPage(latest, parentPageReference: null, icon: null);

        System.Reflection.FieldInfo lastPage = typeof(FormSettings).GetField("_lastSelectedSettingsPageType",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previous = lastPage.GetValue(null);
        try
        {
            form.GotoPage(initial.PageReference);

            accessor.CurrentPage.Should().BeSameAs(latest.GuiControl);
            accessor.InstantSaveNotice.IsVisible.Should().Be(latestSavesImmediately);
            form.Title.Should().Be("Settings - Latest settings");
        }
        finally
        {
            lastPage.SetValue(null, previous);
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_report_expected_page_validation_failures_and_propagate_unexpected_ones()
    {
        WinFormsShims.IMessageBoxHost? originalMessageBoxHost = TryGetMessageBoxHost();
        StubMessageBoxHost messageBoxes = new();
        WinFormsShims.ShimHost.MessageBoxHost = messageBoxes;
        using FormSettings form = new();
        string? caption = null;
        string?[] messages = [];
        int dialogCount = 0;
        bool escapeDismissed = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!window.Classes.Contains("gitextensions-task-dialog"))
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                dialogCount++;
                caption = window.Title;
                messages = [.. window.GetVisualDescendants().OfType<SelectableTextBlock>().Select(control => control.Text)];
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                escapeDismissed = !window.IsVisible;
                if (!escapeDismissed)
                {
                    window.Close();
                }
            });
        });
        try
        {
            FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
            TestPage page = new("Validation")
            {
                SaveException = new SaveSettingsException(new InvalidOperationException("Invalid page value")),
            };
            accessor.SettingsTreeView.AddSettingsPage(page, parentPageReference: null, icon: null);

            accessor.SaveSettings().Should().BeFalse();
            dialogCount.Should().Be(1);
            caption.Should().Be(GitUI.TranslatedStrings.Error);
            messages.Should().Equal("Failed to save all settings", "Invalid page value");
            escapeDismissed.Should().BeTrue();
            messageBoxes.Messages.Should().BeEmpty();

            page.SaveException = new InvalidOperationException("Unexpected page failure");
            Action save = () => accessor.SaveSettings();
            save.Should().Throw<InvalidOperationException>().WithMessage("Unexpected page failure");
        }
        finally
        {
            WinFormsShims.ShimHost.MessageBoxHost = originalMessageBoxHost ?? new StubMessageBoxHost();
        }

        static WinFormsShims.IMessageBoxHost? TryGetMessageBoxHost()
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
    }

    [AvaloniaTest]
    public void FormSettings_should_keep_one_apply_while_the_validation_dialog_is_open()
    {
        using FormSettings form = new();
        FormSettingsTestSupport.Accessor controls = form.GetTestAccessor();
        TestPage page = new("Applying")
        {
            SaveException = new SaveSettingsException(new InvalidOperationException("Invalid page value")),
        };
        controls.SettingsTreeView.AddSettingsPage(page, parentPageReference: null, icon: null);
        form.Show();
        Dispatcher.UIThread.RunJobs();
        int loadsBefore = page.LoadCount;
        int prompts = 0;
        bool remainedOpen = false;
        using IDisposable opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (!window.Classes.Contains("gitextensions-task-dialog"))
            {
                return;
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (++prompts == 1)
                {
                    form.ClickControl(controls.ApplyButton);
                    form.ClickControl(form.FindControl<Button>("buttonOk")!);
                    form.ClickControl(controls.DiscardButton);
                    form.ClickControl(controls.CancelButton);
                    remainedOpen = form.IsVisible;
                }

                window.Close();
            });
        });

        try
        {
            form.ClickControl(controls.ApplyButton);

            prompts.Should().Be(1);
            page.SaveCount.Should().Be(1);
            page.LoadCount.Should().Be(loadsBefore);
            remainedOpen.Should().BeTrue();
            form.IsVisible.Should().BeTrue();

            form.ClickControl(controls.ApplyButton);
            page.SaveCount.Should().Be(2);
            prompts.Should().Be(2);
            form.IsVisible.Should().BeTrue();
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public void FormSettings_modal_close_after_save_should_return_ok_without_reentering_close()
    {
        FormSettings form = new();
        form.GetTestAccessor().MarkSaved();
        Dispatcher.UIThread.Post(form.Close);

        WinFormsShims.DialogResult result = form.ShowDialog(owner: null);

        result.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    public void FormSettings_should_register_and_navigate_to_the_general_page()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();

        GeneralSettingsPage page = accessor.SettingsTreeView.SettingsPages
            .OfType<GeneralSettingsPage>()
            .Single();
        form.GotoPage(GeneralSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        SettingsPageHeaderTestSupport.Accessor headerAccessor = header.GetTestAccessor();
        headerAccessor.Page.Should().BeSameAs(page);
        headerAccessor.Global.IsChecked.Should().BeTrue();
        headerAccessor.Effective.IsVisible.Should().BeFalse();
        page.GetTitle().Should().Be("General");
    }

    [AvaloniaTest]
    [TestCase("Fetch", GitPullAction.Fetch)]
    [TestCase("unmatched", null)]
    public void General_settings_should_save_only_a_selected_pull_action(string input, GitPullAction? selection)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.DefaultPullAction.Value = GitPullAction.FetchAll;
        using GeneralSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 1000, Height = 820 };
        page.LoadSettings();
        window.Show();
        Dispatcher.UIThread.RunJobs();

        ComboBox combo = page.GetTestAccessor().DefaultPullAction;
        combo.IsEditable.Should().BeTrue();
        TranslationCompat.GetTranslateText(combo).Should().BeFalse();
        TextBox editor = combo.GetVisualDescendants().OfType<TextBox>()
            .Single(part => part.Name == "PART_EditableTextBox");
        editor.Text.Should().Be("Fetch all");
        window.ClickControl(editor);
        editor.IsFocused.Should().BeTrue();
        combo.IsDropDownOpen.Should().BeFalse();
        window.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
        window.KeyTextInput(input);
        Dispatcher.UIThread.RunJobs();
        editor.Text.Should().Be(input);

        if (selection is GitPullAction action)
        {
            ComboBoxItem selected = combo.SelectedItem.Should().BeOfType<ComboBoxItem>().Which;
            selected.Content.Should().BeOfType<TranslationString>().Which.Text.Should().Be(input);
            selected.Tag.Should().Be(action);
        }
        else
        {
            combo.SelectedIndex.Should().Be(-1);
            combo.SelectedItem.Should().BeNull();
        }

        page.SaveSettings();
        AppSettings.DefaultPullAction.Value.Should().Be(selection ?? GitPullAction.FetchAll);
        page.LoadSettings();
        editor.Text.Should().Be(selection.HasValue ? input : "Fetch all");
    }

    [AvaloniaTest]
    public void General_settings_should_preserve_special_load_and_save_mappings()
    {
        int originalMaxCommits = AppSettings.MaxRevisionGraphCommits;
        bool originalToolbarStatus = AppSettings.ShowGitStatusInBrowseToolbar;
        bool originalArtificialStatus = AppSettings.ShowGitStatusForArtificialCommits;
        bool originalSubmoduleStatus = AppSettings.ShowSubmoduleStatus;
        bool? originalUpdateModules = AppSettings.UpdateSubmodulesOnCheckout;
        GitPullAction originalPullAction = AppSettings.DefaultPullAction;
        string originalCloneDestination = AppSettings.DefaultCloneDestinationPath;
        try
        {
            AppSettings.MaxRevisionGraphCommits.Value = 42000;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = false;
            AppSettings.ShowGitStatusForArtificialCommits.Value = false;
            AppSettings.ShowSubmoduleStatus.Value = true;
            AppSettings.UpdateSubmodulesOnCheckout.Value = null;
            AppSettings.DefaultPullAction.Value = GitPullAction.FetchAll;
            AppSettings.DefaultCloneDestinationPath.Value = @"D:\Repositories";

            FormSettings form = new();
            FormSettingsTestSupport.Accessor formAccessor = form.GetTestAccessor();
            formAccessor.InitializePages();
            GeneralSettingsPage page = formAccessor.SettingsTreeView.SettingsPages
                .OfType<GeneralSettingsPage>()
                .Single();
            page.LoadSettings();

            GeneralSettingsPageTestSupport.Accessor accessor = page.GetTestAccessor();
            accessor.LimitCommits.IsChecked.Should().BeTrue();
            accessor.MaxCommits.Value.Should().Be(42000);
            accessor.UpdateModules.IsChecked.Should().BeNull();
            accessor.ShowSubmoduleStatusInBrowse.IsEnabled.Should().BeFalse();
            accessor.ShowSubmoduleStatusInBrowse.IsChecked.Should().BeFalse();
            accessor.DefaultPullAction.SelectedItem.Should().BeOfType<ComboBoxItem>()
                .Which.Content!.ToString().Should().Be("Fetch all");
            ComboBoxItem[] pullActions = accessor.DefaultPullAction.Items.OfType<ComboBoxItem>().ToArray();
            pullActions.Should().HaveCount(6);
            foreach (ComboBoxItem item in pullActions)
            {
                AutomationProperties.GetName(item).Should().Be(item.Content!.ToString());
            }

            accessor.DefaultCloneDestination.Text.Should().Be(@"D:\Repositories");

            accessor.ShowGitStatusInToolbar.IsChecked = true;
            accessor.ShowSubmoduleStatusInBrowse.IsChecked = true;
            accessor.LimitCommits.IsChecked = false;
            accessor.UpdateModules.IsChecked = false;
            accessor.DefaultPullAction.SelectedItem = accessor.DefaultPullAction.Items
                .OfType<ComboBoxItem>()
                .Single(item => item.Content?.ToString() == "Pull - rebase");
            accessor.DefaultCloneDestination.Text = @"C:\Source";
            page.SaveSettings();

            AppSettings.ShowSubmoduleStatus.Value.Should().BeTrue();
            AppSettings.MaxRevisionGraphCommits.Value.Should().Be(0);
            AppSettings.UpdateSubmodulesOnCheckout.Value.Should().BeFalse();
            AppSettings.DefaultPullAction.Value.Should().Be(GitPullAction.Rebase);
            AppSettings.DefaultCloneDestinationPath.Value.Should().Be(@"C:\Source");
        }
        finally
        {
            AppSettings.MaxRevisionGraphCommits.Value = originalMaxCommits;
            AppSettings.ShowGitStatusInBrowseToolbar.Value = originalToolbarStatus;
            AppSettings.ShowGitStatusForArtificialCommits.Value = originalArtificialStatus;
            AppSettings.ShowSubmoduleStatus.Value = originalSubmoduleStatus;
            AppSettings.UpdateSubmodulesOnCheckout.Value = originalUpdateModules;
            AppSettings.DefaultPullAction.Value = originalPullAction;
            AppSettings.DefaultCloneDestinationPath.Value = originalCloneDestination;
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_register_and_navigate_to_the_colors_page()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();

        ColorsSettingsPage page = accessor.SettingsTreeView.SettingsPages
            .OfType<ColorsSettingsPage>()
            .Single();
        form.GotoPage(ColorsSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(page);
        page.GetTitle().Should().Be("Colors");
    }

    [AvaloniaTest]
    public void Colors_settings_should_keep_the_native_checkbox_spacing_and_theme_controls()
    {
        using FormSettings form = new();
        form.Show();
        try
        {
            form.GotoPage(ColorsSettingsPage.GetPageReference());
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            SettingsPageHeader header = form.GetTestAccessor().CurrentPage.Should().BeOfType<SettingsPageHeader>().Which;
            ColorsSettingsPage page = header.GetTestAccessor().Page.Should().BeOfType<ColorsSettingsPage>().Which;
            StackPanel options = page.FindControl<StackPanel>("tlpnlRevisionGraph")!;
            options.Children.OfType<CheckBox>().Select(check => check.Bounds.Top).Should().Equal(3, 28, 53, 78, 103, 128);
            GroupBox group = page.FindControl<GroupBox>("gbRevisionGraph")!;
            group.GetVisualDescendants().OfType<Border>().First().CornerRadius.Should().Be(default(CornerRadius));
            page.FindControl<ComboBox>("_NO_TRANSLATE_cbSelectTheme")!.Bounds.Width.Should().Be(213);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, "#FFFFFF", "#F0F0F0", "#A0A0A0")]
    [TestCase(true, "#323232", "#202020", "#464646")]
    public void Colors_settings_should_show_the_split_divider_over_either_half_and_open_on_press(
        bool dark, string face, string dividerLight, string dividerShadow)
    {
        using AppSettingsTestScope settings = new();
        using ColorsSettingsPage page = new();
        using InitializedTestForm window = new()
        {
            Content = page.GuiControl,
            Width = 890,
            Height = 655,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        window.Show();
        Move(new Point(1, 1));
        IconSplitButton owner = page.FindControl<IconSplitButton>("sbOpenThemeFolder")!;
        MenuFlyout menu = (MenuFlyout)owner.Flyout!;
        ScriptSplitButtonPanel panel = owner.GetVisualDescendants().OfType<ScriptSplitButtonPanel>().Single();
        Button primary = panel.Children.OfType<Button>().Single(button => button.Name == "PART_PrimaryButton");
        Button secondary = panel.Children.OfType<Button>().Single(button => button.Name == "PART_SecondaryButton");
        Grid divider = panel.Children.OfType<Grid>().Single();
        Image image = panel.Children.OfType<Image>().Single();
        owner.Bounds.Size.Should().Be(new Avalonia.Size(175, 25));
        primary.Bounds.Should().Be(new Avalonia.Rect(0, 0, 157, 25));
        secondary.Bounds.Should().Be(new Avalonia.Rect(157, 0, 18, 25));
        image.Bounds.Left.Should().Be(4);
        image.Source.Should().BeSameAs(GitUI.Properties.Images.BrowseFileExplorer);
        divider.IsVisible.Should().BeFalse();
        CheckFace();

        foreach (Button part in new[] { primary, secondary })
        {
            Point center = part.TranslatePoint(new Avalonia.Rect(part.Bounds.Size).Center, window)!.Value;
            Move(center);
            part.IsPointerOver.Should().BeTrue();
            CheckFace();
            divider.IsVisible.Should().BeTrue();
            divider.Bounds.Should().Be(new Avalonia.Rect(156, 4, 2, 18));
            divider.Children.OfType<Border>().Select(border => ((ISolidColorBrush)border.Background!).Color)
                .Should().Equal(Color.Parse(dividerLight), Color.Parse(dividerShadow));

            window.MouseDown(center, MouseButton.Left);
            try
            {
                Dispatcher.UIThread.RunJobs();
                menu.IsOpen.Should().BeTrue();
                divider.IsVisible.Should().BeTrue();
                CheckFace();
                CheckFolderMenu();
            }
            finally
            {
                window.MouseUp(center, MouseButton.Left);
                menu.Hide();
                Move(new Point(1, 1));
            }

            menu.IsOpen.Should().BeFalse();
            divider.IsVisible.Should().BeFalse();
        }

        page.GuiControl.FindControl<RadioButton>("GlobalRB")!.Focus(NavigationMethod.Pointer);
        owner.Focus(NavigationMethod.Tab).Should().BeTrue();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        WinFormsFocusAdorner focus = panel.Children.OfType<WinFormsFocusAdorner>().Single();
        focus.IsVisible.Should().BeTrue();
        focus.Bounds.Should().Be(primary.Bounds);
        owner.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        CheckFace();
        Avalonia.Controls.Shapes.Path arrow = panel.Children.OfType<Avalonia.Controls.Shapes.Path>().Single();
        ((ISolidColorBrush)arrow.Fill!).Color.Should().Be(Color.Parse(dividerShadow));

        void CheckFolderMenu()
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            menu.ShowMode.Should().Be(FlyoutShowMode.Transient);
            menu.Popup.Placement.Should().Be(PlacementMode.BottomEdgeAlignedLeft);
            menu.Popup.VerticalOffset.Should().Be(0);
            MenuFlyoutPresenter presenter = (MenuFlyoutPresenter)menu.Popup.Child!;
            presenter.SelectedItem.Should().BeNull();
            MenuItem[] rows = menu.Items.OfType<MenuItem>().ToArray();
            rows.Select(row => row.Name).Should().Equal("tsmiApplicationFolder", "tsmiUserFolder");
            NativeToolStripDropDownLayout.Group metrics = new(owner, [.. rows], null, null);
            double y = metrics.Padding.Top;
            foreach (MenuItem row in rows)
            {
                NativeToolStripDropDownMenuItem.GetUseSystemVisualStyle(row).Should().BeFalse();
                row.IsSelected.Should().BeFalse();
                row.TranslatePoint(default, presenter)!.Value.Should().Be(new Point(0, y));
                row.Bounds.Size.Should().Be(new Avalonia.Size(metrics.ItemWidth, metrics.ItemHeight));
                y += metrics.ItemHeight;
            }

            presenter.Bounds.Size.Should().Be(new Avalonia.Size(metrics.PopupWidth, y + metrics.Padding.Bottom));
        }

        void CheckFace()
        {
            ((ISolidColorBrush)panel.Background!).Color.Should().Be(Color.Parse(face));
            foreach (Button part in panel.Children.OfType<Button>())
            {
                Avalonia.Controls.Presenters.ContentPresenter chrome = part.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Presenters.ContentPresenter>().Single(c => c.Name == "PART_ContentPresenter");
                ((ISolidColorBrush)chrome.Background!).Color.A.Should().Be(0);
                chrome.BorderThickness.Should().Be(default(Thickness));
            }
        }

        void Move(Point position)
        {
            window.MouseMove(position);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    [AvaloniaTest]
    [Platform(Include = "Win")]
    [TestCase(1.0, 170, 22, 36)]
    [TestCase(1.5, 227, 32, 38)]
    public void Colors_settings_context_menu_should_use_the_native_empty_image_column(
        double scale, int popupWidth, int rowHeight, int captionX)
    {
        MenuItem item = new() { Header = "Application folder", FontFamily = new FontFamily("Segoe UI"), FontSize = 9 * 96d / 72 };
        NativeToolStripDropDownLayout.Group menu = new(item, [item], null, null, contextMenuScale: scale);
        menu.PopupWidth.Should().Be(popupWidth);
        menu.ItemHeight.Should().Be(rowHeight);
        (menu.TextRectangle.Left + menu.GetTextPadding(item).Left).Should().Be(captionX);

        item.FlowDirection = FlowDirection.RightToLeft;
        NativeToolStripDropDownLayout.Group mirrored = new(item, [item], null, null, contextMenuScale: scale);
        mirrored.TextRectangle.Right.Should().Be(menu.ItemWidth - menu.TextRectangle.Left);
    }

    [TestCase(1.0, 15, 22)]
    [TestCase(1.25, 20, 24)]
    [TestCase(1.5, 25, 32)]
    public void Colors_settings_context_row_should_round_each_vertical_padding_separately(double scale, int textHeight, int rowHeight)
    {
        NativeToolStripDropDownLayout.Group.GetItemHeight(textHeight, out _, scale).Should().Be(rowHeight);
    }

    [AvaloniaTest]
    [TestCase(1.0)]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Colors_settings_should_keep_context_menu_columns_and_frame_in_device_pixels(double scale)
    {
        using AppSettingsTestScope settings = new();
        using ColorsSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.Show();
        window.SetRenderScaling(scale);
        window.UpdateLayout();
        IconSplitButton owner = page.FindControl<IconSplitButton>("sbOpenThemeFolder")!;
        MenuFlyout menu = (MenuFlyout)owner.Flyout!;
        menu.ShowAt(owner);
        try
        {
            Dispatcher.UIThread.RunJobs();
            MenuFlyoutPresenter presenter = (MenuFlyoutPresenter)menu.Popup.Child!;
            if (TopLevel.GetTopLevel(presenter) is PopupRoot root)
            {
                root.SetRenderScaling(scale);
                root.UpdateLayout();
            }

            window.UpdateLayout();
            MenuItem[] rows = menu.Items.OfType<MenuItem>().ToArray();
            rows.Should().HaveCount(2);
            double tab = Math.Ceiling(Measure(owner, "\t").Width);
            double textWidth = Math.Ceiling(rows.Max(row => Measure(row, (string)row.Header!).Width)) + tab;
            double rowWidth = 25 + 8 + textWidth + 9 + 10 + 8;
            double y = 2;
            foreach (MenuItem row in rows)
            {
                NativeToolStripMenuCaption caption = row.GetVisualDescendants().OfType<NativeToolStripMenuCaption>().Single();
                Border selection = row.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_NativeSelectionBorder");
                (row.TranslatePoint(default, presenter)!.Value.Y * scale).Should().BeApproximately(y, 0.001);
                (row.Bounds.Width * scale).Should().BeApproximately(rowWidth, 0.001);
                (caption.TranslatePoint(default, row)!.Value.X * scale).Should().BeApproximately(25 + 8, 0.001);
                (caption.Bounds.Width * scale).Should().BeApproximately(textWidth, 0.001);
                (caption.Padding.Left * scale).Should().BeApproximately(WinFormsTextMeasurer.GetTextRendererPadding(Font(row)).Left, 0.001);
                selection.BorderThickness.Should().Be(new Thickness(1 / scale));
                y += row.Bounds.Height * scale;
            }

            Border frame = presenter.GetVisualDescendants().OfType<Border>()
                .Single(part => part.Name == "LayoutRoot" && ReferenceEquals(part.TemplatedParent, presenter));
            frame.BorderThickness.Should().Be(new Thickness(1 / scale));
            (presenter.Bounds.Width * scale).Should().BeApproximately(rowWidth + 1, 0.001);
            (presenter.Bounds.Height * scale).Should().BeApproximately(y + 2, 0.001);

            rows[0].Icon = new Border { Width = 16, Height = 16 };
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            rows.Should().OnlyContain(row => !row.Classes.Contains("gitextensions-context-menu-caption"));
        }
        finally
        {
            menu.Hide();
        }

        TextBlock Font(TemplatedControl control) => new()
        {
            FontFamily = control.FontFamily,
            FontStyle = control.FontStyle,
            FontWeight = control.FontWeight,
            FontSize = control.FontSize * scale,
        };

        Avalonia.Size Measure(TemplatedControl control, string text)
            => WinFormsTextMeasurer.MeasureTextRenderer(Font(control), text);
    }

    [Test]
    public void Colors_settings_should_keep_the_split_width_and_image_inset_in_device_pixels()
    {
        Avalonia.Size size = new(175, 25);
        ScriptSplitButtonPanel.GetPartBounds("PART_SecondaryButton", size, 1.5).Width.Should().Be(12);
        ScriptSplitButtonPanel.GetPartBounds("PART_SplitImage", size, 1.5).Left.Should().BeApproximately(4 / 1.5, 0.001);
        ScriptSplitButtonPanel.GetPartBounds("PART_SplitArrow", size, 1.5).Height.Should().Be(2);
    }

    [AvaloniaTest]
    public void Colors_settings_should_map_graph_options_and_supported_themes()
    {
        bool originalMulticolorBranches = AppSettings.MulticolorBranches;
        bool originalAlternateBackColor = AppSettings.RevisionGraphDrawAlternateBackColor;
        bool originalNonRelativesGray = AppSettings.RevisionGraphDrawNonRelativesGray;
        bool originalNonRelativesTextGray = AppSettings.RevisionGraphDrawNonRelativesTextGray;
        bool originalHighlightAuthored = AppSettings.HighlightAuthoredRevisions;
        bool originalFillRefLabels = AppSettings.FillRefLabels;
        ThemeId originalThemeId = AppSettings.ThemeId;
        string[] originalThemeVariations = AppSettings.ThemeVariations;
        bool originalUseSystemVisualStyle = AppSettings.UseSystemVisualStyle;
        try
        {
            ThemeId selectedTheme = ThemeId.DefaultDark;
            AppSettings.MulticolorBranches.Value = true;
            AppSettings.RevisionGraphDrawAlternateBackColor.Value = false;
            AppSettings.RevisionGraphDrawNonRelativesGray.Value = true;
            AppSettings.RevisionGraphDrawNonRelativesTextGray.Value = false;
            AppSettings.HighlightAuthoredRevisions.Value = true;
            AppSettings.FillRefLabels.Value = false;
            AppSettings.ThemeId = selectedTheme;
            AppSettings.ThemeVariations = [ThemeVariations.Colorblind];
            AppSettings.UseSystemVisualStyle.Value = false;
            AvaloniaThemeSettings.ApplyAppSettings();

            FormSettings form = new();
            FormSettingsTestSupport.Accessor formAccessor = form.GetTestAccessor();
            formAccessor.InitializePages();
            ColorsSettingsPage page = formAccessor.SettingsTreeView.SettingsPages
                .OfType<ColorsSettingsPage>()
                .Single();
            page.LoadSettings();

            CheckBox multicolorBranches = page.FindControl<CheckBox>("MulticolorBranches")!;
            CheckBox drawAlternateBackColor = page.FindControl<CheckBox>("chkDrawAlternateBackColor")!;
            CheckBox drawNonRelativesGray = page.FindControl<CheckBox>("DrawNonRelativesGray")!;
            CheckBox drawNonRelativesTextGray = page.FindControl<CheckBox>("DrawNonRelativesTextGray")!;
            CheckBox highlightAuthored = page.FindControl<CheckBox>("chkHighlightAuthored")!;
            CheckBox fillRefLabels = page.FindControl<CheckBox>("chkFillRefLabels")!;
            CheckBox colorblind = page.FindControl<CheckBox>("chkColorblind")!;
            CheckBox useSystemVisualStyle = page.FindControl<CheckBox>("chkUseSystemVisualStyle")!;
            SplitButton openThemeFolder = page.FindControl<SplitButton>("sbOpenThemeFolder")!;
            MenuFlyout openThemeFolders = (MenuFlyout)page.FindControl<SplitButton>("sbOpenThemeFolder")!.Flyout!;
            Control restartNeeded = page.FindControl<Control>("_NO_TRANSLATE_restartNeededPanel")!;
            multicolorBranches.IsChecked.Should().BeTrue();
            drawAlternateBackColor.IsChecked.Should().BeFalse();
            drawNonRelativesGray.IsChecked.Should().BeTrue();
            drawNonRelativesTextGray.IsChecked.Should().BeFalse();
            highlightAuthored.IsChecked.Should().BeTrue();
            fillRefLabels.IsChecked.Should().BeFalse();
            page.SelectedThemeId.Should().Be(selectedTheme);
            colorblind.IsChecked.Should().BeTrue();
            colorblind.IsVisible.Should().BeTrue();
            useSystemVisualStyle.IsVisible.Should().BeTrue();
            openThemeFolder.IsVisible.Should().BeTrue();
            openThemeFolders.Should().BeOfType<WinFormsMenuFlyout>().Subject.Name.Should().Be("cmsOpenThemeFolders");
            openThemeFolders.Items.Should().HaveCount(2);
            openThemeFolders.Items.OfType<MenuItem>().Select(item => item.Header)
                .Should().Equal("Application folder", "User folder");
            restartNeeded.IsVisible.Should().BeFalse();

            page.SaveSettings();
            AppSettings.ThemeId.Should().Be(selectedTheme);

            multicolorBranches.IsChecked = false;
            drawAlternateBackColor.IsChecked = true;
            drawNonRelativesGray.IsChecked = false;
            drawNonRelativesTextGray.IsChecked = true;
            highlightAuthored.IsChecked = false;
            fillRefLabels.IsChecked = true;
            page.SelectedThemeId = ThemeId.DefaultLight;

            restartNeeded.IsVisible.Should().BeTrue();
            colorblind.IsChecked.Should().BeFalse();
            page.SaveSettings();

            AppSettings.MulticolorBranches.Value.Should().BeFalse();
            AppSettings.RevisionGraphDrawAlternateBackColor.Value.Should().BeTrue();
            AppSettings.RevisionGraphDrawNonRelativesGray.Value.Should().BeFalse();
            AppSettings.RevisionGraphDrawNonRelativesTextGray.Value.Should().BeTrue();
            AppSettings.HighlightAuthoredRevisions.Value.Should().BeFalse();
            AppSettings.FillRefLabels.Value.Should().BeTrue();
            AppSettings.ThemeId.Should().Be(ThemeId.DefaultLight);
            AppSettings.ThemeVariations.Should().BeEmpty();
            AppSettings.UseSystemVisualStyle.Value.Should().BeFalse();
        }
        finally
        {
            AppSettings.MulticolorBranches.Value = originalMulticolorBranches;
            AppSettings.RevisionGraphDrawAlternateBackColor.Value = originalAlternateBackColor;
            AppSettings.RevisionGraphDrawNonRelativesGray.Value = originalNonRelativesGray;
            AppSettings.RevisionGraphDrawNonRelativesTextGray.Value = originalNonRelativesTextGray;
            AppSettings.HighlightAuthoredRevisions.Value = originalHighlightAuthored;
            AppSettings.FillRefLabels.Value = originalFillRefLabels;
            AppSettings.ThemeId = originalThemeId;
            AppSettings.ThemeVariations = originalThemeVariations;
            AppSettings.UseSystemVisualStyle.Value = originalUseSystemVisualStyle;
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    [AvaloniaTest]
    public void Colors_settings_should_preserve_original_translation_keys()
    {
        ColorsSettingsPage page = new();
        ITranslation translation = Substitute.For<ITranslation>();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "gbRevisionGraph", "Text", "Revision graph");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "MulticolorBranches", "Text", "Multicolor branches");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "lblRestartNeeded", "Text", "Restart required to apply changes");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "chkUseSystemVisualStyle", "Text", "Use system-defined visual style (looks bad with dark colors)");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "sbOpenThemeFolder", "Text", "Open theme folder");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "chkColorblind", "Text", "Colorblind");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "tsmiApplicationFolder", "Text", "Application folder");
        translation.Received(1).AddTranslationItem(
            nameof(ColorsSettingsPage), "tsmiUserFolder", "Text", "User folder");
    }

    [AvaloniaTest]
    public void FormSettings_should_emit_the_unattached_git_path_warning()
    {
        using FormSettings form = new();
        ITranslation translation = Substitute.For<ITranslation>();

        form.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(FormSettings), "label10", "Text",
            "You need to set the correct path to \r\ngit.cmd before you can change\r\nany global setting.\r\n");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_and_navigate_to_the_git_paths_page()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();

        accessor.SettingsTreeView.SettingsPages.OfType<GitSettingsGroup>().Should().ContainSingle();
        GitSettingsPage page = accessor.SettingsTreeView.SettingsPages.OfType<GitSettingsPage>().Single();
        form.GotoPage(GitSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(page);
        page.GetTitle().Should().Be("Paths");
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Git_settings_should_load_save_and_hide_windows_only_tools_on_native_unix(bool overrideGlobalConfig)
    {
        using AppSettingsTestScope settings = new();
        string originalGitCommand = AppSettings.GitCommandValue;
        string originalLinuxToolsDirectory = AppSettings.LinuxToolsDir;
        string? originalPath = Environment.GetEnvironmentVariable("PATH");
        string? originalHome = Environment.GetEnvironmentVariable("HOME");
        string? originalXdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string? originalGlobalConfig = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        string temporaryDirectory = Path.Combine(Path.GetTempPath(), $"gitext-git-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(Path.Join(temporaryDirectory, OperatingSystem.IsWindows() ? "sh.exe" : "sh"), string.Empty);
        try
        {
            AppSettings.CustomHomeDir.Value = temporaryDirectory;
            Environment.SetEnvironmentVariable("HOME", temporaryDirectory);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", temporaryDirectory);
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", overrideGlobalConfig ? Path.Join(temporaryDirectory, "config") : null);
            string gitExecutableName = OperatingSystem.IsWindows() ? "git.exe" : "git";
            PathUtil.TryFindFullPath(gitExecutableName, out string? gitPath).Should().BeTrue();
            AppSettings.GitCommandValue = gitPath!;
            if (OperatingSystem.IsWindows())
            {
                AppSettings.LinuxToolsDir = temporaryDirectory;
            }

            FormSettings form = new();
            FormSettingsTestSupport.Accessor formAccessor = form.GetTestAccessor();
            formAccessor.InitializePages();
            GitSettingsPage page = formAccessor.SettingsTreeView.SettingsPages.OfType<GitSettingsPage>().Single();
            page.LoadSettings();

            TextBox gitPathControl = page.FindControl<TextBox>("GitPath")!;
            TextBlock environmentStatus = page.FindControl<TextBlock>("homeIsSetToLabel")!;
            TextBox linuxToolsDir = page.FindControl<TextBox>("LinuxToolsDir")!;
            Control linuxToolsLabel = page.FindControl<Control>("lblShPath")!;
            Control downloadGit = page.FindControl<Control>("downloadGitForWindows")!;
            gitPathControl.Text.Should().Be(gitPath);
            string environmentName = overrideGlobalConfig ? "GIT_CONFIG_GLOBAL" : "HOME";
            environmentStatus.Text.Should().Contain(OperatingSystem.IsWindows() ? $"%{environmentName}%" : $"${environmentName}");
            linuxToolsDir.IsVisible.Should().Be(OperatingSystem.IsWindows());
            linuxToolsLabel.IsVisible.Should().Be(OperatingSystem.IsWindows());
            downloadGit.IsVisible.Should().Be(OperatingSystem.IsWindows());

            gitPathControl.Text = "git";
            if (OperatingSystem.IsWindows())
            {
                linuxToolsDir.Text = temporaryDirectory;
            }

            page.SaveSettings();
            AppSettings.GitCommandValue.Should().Be("git");
            if (OperatingSystem.IsWindows())
            {
                Path.TrimEndingDirectorySeparator(AppSettings.LinuxToolsDir).Should().Be(temporaryDirectory);
            }
        }
        finally
        {
            AppSettings.GitCommandValue = originalGitCommand;
            AppSettings.LinuxToolsDir = originalLinuxToolsDirectory;
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", originalGlobalConfig);
            Environment.SetEnvironmentVariable("HOME", originalHome);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", originalXdgConfig);
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    [AvaloniaTest]
    public void FormFixHome_should_apply_a_readable_custom_home()
    {
        string originalCustomHome = AppSettings.CustomHomeDir;
        bool originalUserProfileHome = AppSettings.UserProfileHomeDir;
        string? originalHome = Environment.GetEnvironmentVariable("HOME");
        string temporaryDirectory = Path.Combine(Path.GetTempPath(), $"gitext-home-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
        File.WriteAllText(Path.Join(temporaryDirectory, ".gitconfig"), "[user]");
        try
        {
            FormFixHome form = new();
            FormFixHomeTestSupport.Accessor accessor = form.GetTestAccessor();
            accessor.OtherHome.IsChecked = true;
            accessor.OtherHomeDirectory.Text = temporaryDirectory;

            accessor.ApplySettings().Should().BeTrue();

            AppSettings.CustomHomeDir.Value.Should().Be(temporaryDirectory);
            AppSettings.UserProfileHomeDir.Value.Should().BeFalse();
            EnvironmentConfiguration.GetHomeDir().Should().Be(temporaryDirectory);
            FormFixHome.TestAccessor.HasGlobalGitConfig(temporaryDirectory).Should().BeTrue();
        }
        finally
        {
            AppSettings.CustomHomeDir.Value = originalCustomHome;
            AppSettings.UserProfileHomeDir.Value = originalUserProfileHome;
            Environment.SetEnvironmentVariable("HOME", originalHome);
            Directory.Delete(temporaryDirectory, recursive: true);
        }
    }

    [AvaloniaTest]
    public void Git_and_home_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        GitSettingsPage page = new();
        FormFixHome home = new();

        page.AddTranslationItems(translation);
        home.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(GitSettingsPage), "lblGitCommand", "Text", "Command used to run git (git.cmd or git.exe)");
        translation.Received(1).AddTranslationItem(
            nameof(GitSettingsPage), "ChangeHomeButton", "Text", "Change HOME");
        translation.Received(1).AddTranslationItem(
            nameof(FormFixHome), "groupBox8", "Text", "Environment");
        translation.Received(1).AddTranslationItem(
            nameof(FormFixHome), "otherHome", "Text", "&Other");
    }

    [AvaloniaTest]
    [TestCase(false, "#A0A0A0")]
    [TestCase(true, "#4A4A4A")]
    public void Disabled_settings_toggles_should_use_the_control_surface_caption(bool dark, string expected)
    {
        using AppSettingsTestScope settings = new();
        using DetailedSettingsPage detailed = new();
        using GitConfigSettingsPage config = new();
        using InitializedTestForm window = new()
        {
            Width = 890,
            Height = 655,
            RequestedThemeVariant = dark ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light,
        };
        window.Show();

        Check(detailed, detailed.FindControl<CheckBox>("chkMergeGraphLanesHavingCommonParent")!);
        Check(config, config.FindControl<RadioButton>("globalAutoCrlfInput")!);

        void Check(SettingsPageBase page, ToggleButton toggle)
        {
            window.Content = page.GuiControl;
            Dispatcher.UIThread.RunJobs();
            // The revision graph group starts disabled outside the global settings layer.
            if (page is DetailedSettingsPage)
            {
                page.FindControl<GroupBox>("gbRevisionGraph")!.IsEnabled = true;
            }

            toggle.IsEffectivelyEnabled.Should().BeTrue();
            toggle.IsChecked = true;
            Color enabled = Caption();
            enabled.Should().NotBe(Color.Parse(expected));

            page.IsEnabled = false;
            Caption().Should().Be(Color.Parse(expected));
            page.IsEnabled = true;
            Caption().Should().Be(enabled);

            toggle.IsChecked = false;
            toggle.IsEnabled = false;
            Caption().Should().Be(Color.Parse(expected));
            toggle.IsEnabled = true;
            Caption().Should().Be(enabled);

            ComponentStateDriver driver = new(window);
            driver.Inspect(toggle);
            driver.Issues.Should().BeEmpty();
            driver.Passed.Should().BeTrue();

            Color Caption() => toggle.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_register_and_navigate_to_both_git_config_pages()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();

        GitConfigSettingsPage configPage = accessor.SettingsTreeView.SettingsPages
            .OfType<GitConfigSettingsPage>()
            .Single();
        GitConfigAdvancedSettingsPage advancedPage = accessor.SettingsTreeView.SettingsPages
            .OfType<GitConfigAdvancedSettingsPage>()
            .Single();

        form.GotoPage(GitConfigSettingsPage.GetPageReference());
        SettingsPageHeader configHeader = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        configHeader.GetTestAccessor().Page.Should().BeSameAs(configPage);
        configPage.GetTitle().Should().Be("Config");

        form.GotoPage(new SettingsPageReferenceByType(typeof(GitConfigAdvancedSettingsPage)));
        SettingsPageHeader advancedHeader = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        advancedHeader.GetTestAccessor().Page.Should().BeSameAs(advancedPage);
        advancedPage.GetTitle().Should().Be("Advanced");
    }

    [AvaloniaTest]
    public void FormSettings_should_offer_the_supported_built_in_editor_command_first()
    {
        string[] editors = EditorHelper.GetEditors();
        editors[0].Should().Be(EditorHelper.GetBuiltInEditorCommand());
        editors[0].Should().EndWith($"GitExtensions.Avalonia{(OperatingSystem.IsWindows() ? ".exe" : string.Empty)}\" fileeditor");

        FormSettings form = new();
        Action initializePages = () => form.GetTestAccessor().InitializePages();
        initializePages.Should().NotThrow();
    }

    [AvaloniaTest]
    [TestCase(true)]
    [TestCase(false)]
    public async Task Built_in_editor_command_should_preserve_its_launch_arguments_through_Git(bool managed)
    {
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        GitModule module = repository.Module;
        string installDirectory = Path.Combine(module.WorkingDir, ".git", "editor with $special 'path'");
        Directory.CreateDirectory(installDirectory);
        string host = Path.Combine(installDirectory, managed ? "dotnet" : "GitExtensions.Avalonia");
        string entryAssembly = Path.Combine(installDirectory, "GitExtensions.Avalonia.dll");
        string command = EditorHelper.FormatBuiltInEditorCommand(host, entryAssembly);
        string script = managed
            ? "#!/bin/sh\n[ \"$#\" -eq 3 ] && [ \"$2\" = fileeditor ] && printf 'managed editor\\n\\n%s\\n' \"$1\" > \"$3\"\n"
            : "#!/bin/sh\n[ \"$#\" -eq 2 ] && [ \"$1\" = fileeditor ] && printf 'apphost editor\\n' > \"$2\"\n";
        File.WriteAllText(host, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(host, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        module.SetSetting("core.editor", command.ConvertPathToGitSetting()!);
        module.SetSetting("commit.gpgsign", "false");
        string? originalEditor = Environment.GetEnvironmentVariable("GIT_EDITOR");
        try
        {
            Environment.SetEnvironmentVariable("GIT_EDITOR", null);
            ExecutionResult result = await module.GitExecutable.ExecuteAsync("commit --allow-empty", throwOnErrorExit: false);

            result.ExitedSuccessfully.Should().BeTrue(result.AllOutput);
            module.GitExecutable.GetOutput("log -1 --format=%s").Trim().Should().Be(managed ? "managed editor" : "apphost editor");
            module.GitExecutable.GetOutput("log -1 --format=%b").Trim().Should().Be(managed ? entryAssembly.ToPosixPath() : string.Empty);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_EDITOR", originalEditor);
        }
    }

    [Test]
    public void Common_settings_registry_lookup_should_be_limited_to_Windows()
    {
        typeof(CommonLogic).GetMethod(nameof(CommonLogic.GetRegistryValue))!
            .GetCustomAttributes(typeof(System.Runtime.Versioning.SupportedOSPlatformAttribute), false)
            .Cast<System.Runtime.Versioning.SupportedOSPlatformAttribute>().Single().PlatformName.Should().Be("windows");
        if (OperatingSystem.IsWindows())
        {
            const string subkey = @"Control Panel\International";
            const string key = "sShortDate";
            using Microsoft.Win32.RegistryKey? locale = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(subkey);
            string expected = locale!.GetValue(key).Should().BeOfType<string>().Which;
            CommonLogic.GetRegistryValue(Microsoft.Win32.Registry.CurrentUser, subkey, key).Should().Be(expected);
            CommonLogic.GetRegistryValue(Microsoft.Win32.Registry.CurrentUser, subkey, Guid.NewGuid().ToString()).Should().BeEmpty();
        }
    }

    [AvaloniaTest]
    public void Common_settings_logic_should_register_the_original_file_picker_title()
    {
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        ITranslation translation = Substitute.For<ITranslation>();

        logic.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(CommonLogic), "_selectFile", "Text", "Select file");
    }

    [AvaloniaTest]
    public void Appearance_tables_should_align_labels_and_fit_the_widest_translated_choice()
    {
        using AppearanceSettingsPage page = new();
        TextBlock longestLabel = page.FindControl<TextBlock>("lblSpellingDictionary")!;
        longestLabel.Text = new string('W', 42);
        ComboBox truncation = page.FindControl<ComboBox>("truncatePathMethod")!;
        truncation.ItemsSource = (string[])["Short", new string('M', 32)];
        truncation.SelectedIndex = 0;

        Window window = new() { Content = page.GuiControl, Width = 1150, Height = 760 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Grid general = truncation.GetVisualAncestors().OfType<Grid>().First();
            Grid author = page.FindControl<Grid>("tlpnlAuthor")!;
            Grid language = page.FindControl<Grid>("tlpnlLanguage")!;
            longestLabel.Measure(Avalonia.Size.Infinity);
            Grid[] tables = [general, author, language];
            foreach (Grid table in tables)
            {
                table.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(longestLabel.DesiredSize.Width, 1);
                table.ColumnDefinitions[1].ActualWidth.Should().BeApproximately(general.ColumnDefinitions[1].ActualWidth, 1);
            }

            general.ColumnDefinitions[1].ActualWidth.Should().BeGreaterThan(180);
            truncation.SelectedIndex.Should().Be(0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Browse_settings_tables_should_fit_the_output_history_caption_and_help_icon(double renderScaling)
    {
        using FormBrowseRepoSettingsPage page = new();
        Grid general = page.FindControl<Grid>("tlpnlGeneral")!;
        Grid tabs = page.FindControl<Grid>("tlpnlTabs")!;
        SettingsCheckBox outputHistory = page.FindControl<SettingsCheckBox>("chkShowOutputHistoryAsTab")!;
        Window window = new() { Content = page.GuiControl, Width = 780, Height = 710 };
        window.SetRenderScaling(renderScaling);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            outputHistory.Measure(Avalonia.Size.Infinity);
            tabs.ColumnDefinitions[0].ActualWidth.Should().BeGreaterThanOrEqualTo(outputHistory.DesiredSize.Width - 1);
            general.ColumnDefinitions[0].ActualWidth.Should().BeApproximately(tabs.ColumnDefinitions[0].ActualWidth, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.25)]
    [TestCase(1.5)]
    public void Shell_extension_settings_should_fill_the_page_and_keep_the_context_list_inside_it(double renderScaling)
    {
        using ShellExtensionSettingsPage page = new();
        Grid layout = page.FindControl<Grid>("tlpnlMain")!;
        GroupBox integration = page.FindControl<GroupBox>("gbExplorerIntegration")!;
        ListBox entries = page.FindControl<ListBox>("_NO_TRANSLATE_chlMenuEntries")!;
        Window window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.SetRenderScaling(renderScaling);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            integration.TranslatePoint(default, page)!.Value.Y.Should().BeApproximately(page.Padding.Top + integration.Margin.Top, 1);
            page.FindControl<Button>("RegisterButton")!.Padding.Should().Be(default(Thickness));
            page.FindControl<Button>("UnregisterButton")!.Padding.Should().Be(default(Thickness));
            double listBottom = entries.TranslatePoint(default, layout)!.Value.Y + entries.Bounds.Height;
            listBottom.Should().BeLessThanOrEqualTo(layout.Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Shell_extension_checked_list_should_draw_a_check_for_cascaded_commands()
    {
        using ShellExtensionSettingsPage page = new();
        ListBox entries = page.FindControl<ListBox>("_NO_TRANSLATE_chlMenuEntries")!;
        Window window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            CheckBox entry = entries.Items.OfType<CheckBox>().First();
            entry.IsChecked = null;
            window.UpdateLayout();
            Avalonia.Controls.Shapes.Path check = entry.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                .Single(part => part.Name == "PART_CheckGlyph");
            Border indeterminate = entry.GetVisualDescendants().OfType<Border>()
                .Single(part => part.Name == "PART_IndeterminateGlyph");

            entry.IsEnabled.Should().BeTrue();
            check.IsVisible.Should().BeTrue();
            indeterminate.IsVisible.Should().BeFalse();
            entry.IsChecked = false;
            check.IsVisible.Should().BeFalse();
            entry.IsChecked = true;
            check.IsVisible.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Settings_buttons_should_fit_the_Git_path_rows()
    {
        using GitSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 960, Height = 720 };
        window.Show();

        Button browse = CheckSettingsButton(window, page, "BrowseGitPath");
        CheckGap(browse, "GitPath");
        if (page.FindControl<Button>("BrowseLinuxToolsDir")!.IsVisible)
        {
            Button tools = CheckSettingsButton(window, page, "BrowseLinuxToolsDir");
            CheckGap(tools, "LinuxToolsDir");
            tools.Bounds.Width.Should().Be(browse.Bounds.Width);
        }

        CheckSettingsButton(window, page, "ChangeHomeButton");

        void CheckGap(Button button, string field)
        {
            TextBox editor = page.FindControl<TextBox>(field)!;
            (button.Bounds.Left - editor.Bounds.Right).Should().BeApproximately(6, 1);
            button.Bounds.Center.Y.Should().BeApproximately(editor.Bounds.Center.Y, 1);
        }
    }

    [AvaloniaTest]
    public void Settings_buttons_should_share_the_Git_config_action_column()
    {
        using GitConfigSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 960, Height = 720 };
        window.Show();

        Button encoding = CheckSettingsButton(window, page, "ConfigureEncoding");
        encoding.Bounds.Size.Should().Be(new Avalonia.Size(123, 25));
        string[] names =
        [
            "btnMergeToolBrowse", "btnMergeToolCommandSuggest", "btnDiffToolBrowse", "btnDiffToolCommandSuggest", "btnCommitTemplateBrowse",
        ];
        foreach (string name in names)
        {
            Button action = CheckSettingsButton(window, page, name);
            action.Bounds.Left.Should().Be(encoding.Bounds.Left);
            action.Bounds.Size.Should().Be(encoding.Bounds.Size);
        }
    }

    [AvaloniaTest]
    public void Settings_buttons_should_fit_the_diff_viewer_save_caption()
    {
        using DiffViewerSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.Show();

        Button save = CheckSettingsButton(window, page, "btnSaveCurrentViewSettingsAsDefault");
        CheckBox next = page.FindControl<CheckBox>("chkRememberIgnoreWhiteSpacePreference")!;
        save.Bounds.Bottom.Should().BeLessThanOrEqualTo(next.Bounds.Top);
    }

    [AvaloniaTest]
    public void Settings_buttons_should_keep_the_console_reset_icon_next_to_the_font()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ConEmuConsoleFont = new WinFormsShims.Font("Courier New", 11);
        using ConsoleStyleSettingsPage page = new();
        page.LoadSettings();
        using InitializedTestForm window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.Show();

        Button reset = CheckSettingsButton(window, page, "consoleFontResetButton");
        Button font = page.FindControl<Button>("consoleFontChangeButton")!;
        reset.Bounds.Size.Should().Be(new Avalonia.Size(26, 26));
        (reset.Bounds.Left - font.Bounds.Right).Should().BeApproximately(4, 1);
        Image icon = reset.GetVisualDescendants().OfType<Image>().Single();
        icon.Bounds.Size.Should().Be(new Avalonia.Size(16, 16));
        icon.Source.Should().BeSameAs(GitUI.Properties.Images.ResetWorkingDirChanges);
    }

    private static Button CheckSettingsButton(Window window, SettingsPageWithHeader page, string name)
    {
        Button button = page.FindControl<Button>(name)!;
        ContentControl scope = page.GuiControl.FindControl<ContentControl>("settingsPagePanel")!;
        // Exercise the template independently of the configured diff and merge tools.
        button.IsEnabled = true;
        page.GuiControl.FindControl<RadioButton>("GlobalRB")!.Focus(NavigationMethod.Pointer);
        window.MouseMove(new Point(1, 1));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        button.IsEffectivelyVisible.Should().BeTrue(name);
        button.IsEffectivelyEnabled.Should().BeTrue(name);
        Avalonia.Rect bounds = button.Bounds;
        bounds.Height.Should().BeGreaterThanOrEqualTo(23, name);
        Border chrome = button.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_NativeButtonChrome");
        chrome.Bounds.Size.Should().Be(bounds.Size);
        CheckChrome(string.Empty);
        Image? image = button.GetVisualDescendants().OfType<Image>().SingleOrDefault();
        IImage? source = image?.Source;
        if (image is null)
        {
            TextBlock caption = button.GetVisualDescendants().OfType<TextBlock>().Single();
            (bounds.Width - caption.TextLayout.WidthIncludingTrailingWhitespace).Should().BeGreaterThanOrEqualTo(6, name);
        }

        window.MouseMove(button.TranslatePoint(new Avalonia.Rect(bounds.Size).Center, window)!.Value);
        Dispatcher.UIThread.RunJobs();
        button.IsPointerOver.Should().BeTrue(name);
        CheckChrome("PointerOver");
        scope.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        button.IsEffectivelyEnabled.Should().BeFalse(name);
        CheckChrome("Disabled");
        button.Bounds.Should().Be(bounds);
        if (image is not null)
        {
            image.Source.Should().NotBeNull().And.NotBeSameAs(source);
        }

        scope.IsEnabled = true;
        window.MouseMove(new Point(1, 1));
        Dispatcher.UIThread.RunJobs();
        CheckChrome(string.Empty);
        button.Bounds.Should().Be(bounds);
        if (image is not null)
        {
            image.Source.Should().BeSameAs(source);
        }

        return button;

        void CheckChrome(string state)
        {
            button.TryFindResource($"GitExtensionsNativeButton{state}BackgroundBrush", button.ActualThemeVariant, out object? fill).Should().BeTrue();
            button.TryFindResource($"GitExtensionsNativeButton{state}BorderBrush", button.ActualThemeVariant, out object? edge).Should().BeTrue();
            chrome.Background.Should().BeSameAs(fill, name);
            chrome.BorderBrush.Should().BeSameAs(edge, name);
        }
    }

    [AvaloniaTest]
    public void Diff_viewer_settings_should_space_plain_and_help_checkboxes_as_table_rows()
    {
        using DiffViewerSettingsPage page = new();
        Window window = new() { Content = page.GuiControl, Width = 890, Height = 655 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            StackPanel rows = page.FindControl<StackPanel>("tlpnlGeneral")!;
            Control[] checkboxes = [.. rows.Children.Where(control => control is CheckBox or SettingsCheckBox)];
            checkboxes.Should().NotBeEmpty();
            checkboxes.Should().OnlyContain(control => control.Margin == new Thickness(0, 3));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Ssh_notice_should_keep_translation_text_without_laying_out_a_trailing_blank_row()
    {
        using SshSettingsPage page = new();
        TextBlock notice = page.FindControl<TextBlock>("label18")!;

        notice.Text.Should().EndWith("\n");
        const string translatedText = "First translated line\r\nSecond translated line\r\n";
        notice.Text = translatedText;
        notice.Measure(Avalonia.Size.Infinity);
        notice.Text.Should().Be(translatedText);
        notice.TextLayout.TextLines.Should().HaveCount(2);

        page.FindControl<RadioButton>("OpenSSH")!.IsChecked = true;
        page.FindControl<TextBox>("OtherSsh")!.IsEnabled.Should().BeFalse();
        page.FindControl<Button>("OtherSshBrowse")!.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void General_settings_should_route_the_clone_destination_to_the_owner_picker(bool cancel)
    {
        using GeneralSettingsPage page = new();
        using InitializedTestForm owner = new() { Content = page.GuiControl, Width = 1000, Height = 820 };
        string previous = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        string? selected = cancel ? null : Path.Combine(previous, "clone");
        string? initial = null;
        using IDisposable picker = DialogTestSupport.UseNativeFolderPicker(owner, folder =>
        {
            initial = folder;
            return selected;
        });
        try
        {
            owner.Show();
            ComboBox destination = page.FindControl<ComboBox>("cbDefaultCloneDestination")!;
            destination.Text = previous;
            page.FindControl<Button>("btnDefaultDestinationBrowse")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            initial.Should().Be(previous);
            destination.Text.Should().Be(selected ?? previous);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true)]
    [TestCase(false)]
    public void Settings_help_should_send_the_privacy_or_shell_page_to_the_browser(bool privacy)
    {
        using GeneralSettingsPage general = new();
        using ShellExtensionSettingsPage extension = new();
        Control page = privacy ? general : extension;
        string url = privacy ? "https://github.com/gitextensions/gitextensions/blob/master/setup/assets/PrivacyPolicy.md"
            : GitUI.UserManual.UserManual.UrlFor("settings", "shell-extension");
        WinFormsShims.IOsShell original = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        Window window = new() { Content = page, Width = 1000, Height = 820 };
        WinFormsShims.ShimHost.OsShell = shell;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.ClickControl(page.FindControl<Control>(privacy ? "llblTelemetryPrivacyLink" : "menuHelp")!);
            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = original;
            window.Close();
        }
    }

    [AvaloniaTest]
    public void General_tables_should_align_the_privacy_link_with_the_clone_destination()
    {
        using GeneralSettingsPage page = new();
        TextBlock destinationLabel = page.FindControl<TextBlock>("lblDefaultCloneDestination")!;
        destinationLabel.Text = new string('W', 33);
        Control destination = page.FindControl<ComboBox>("cbDefaultCloneDestination")!;
        Control privacyLink = page.FindControl<HyperlinkButton>("llblTelemetryPrivacyLink")!;
        Window window = new() { Content = page.GuiControl, Width = 1150, Height = 760 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            double destinationX = destination.TranslatePoint(default, page)!.Value.X - destination.Margin.Left;
            double privacyLinkX = privacyLink.TranslatePoint(default, page)!.Value.X - privacyLink.Margin.Left;
            privacyLinkX.Should().BeApproximately(destinationX, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void General_settings_should_keep_the_source_rows_and_editor_column_aligned()
    {
        using GeneralSettingsPage page = new();
        CheckBox renames = page.FindControl<CheckBox>("chkFollowRenamesInFileHistory")!;
        CheckBox exactRenames = page.FindControl<CheckBox>("chkFollowRenamesInFileHistoryExact")!;
        ComboBox destination = page.FindControl<ComboBox>("cbDefaultCloneDestination")!;
        Button browse = page.FindControl<Button>("btnDefaultDestinationBrowse")!;
        ComboBox pullAction = page.FindControl<ComboBox>("cboDefaultPullAction")!;
        NumericUpDown timeout = page.FindControl<NumericUpDown>("RevisionGridQuickSearchTimeout")!;
        Window window = new() { Content = page.GuiControl, Width = 1000, Height = 820 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Point destinationOrigin = destination.TranslatePoint(default, page)!.Value;
            Point pullOrigin = pullAction.TranslatePoint(default, page)!.Value;
            Point timeoutOrigin = timeout.TranslatePoint(default, page)!.Value;
            renames.TranslatePoint(default, page)!.Value.Y.Should().BeApproximately(
                exactRenames.TranslatePoint(default, page)!.Value.Y, 1);
            pullOrigin.X.Should().BeApproximately(destinationOrigin.X, 1);
            timeoutOrigin.X.Should().BeApproximately(destinationOrigin.X, 1);
            timeoutOrigin.Y.Should().BeGreaterThan(pullOrigin.Y + pullAction.Bounds.Height);
            browse.Bounds.Height.Should().BeGreaterThanOrEqualTo(23);
            browse.TranslatePoint(new Avalonia.Rect(browse.Bounds.Size).Center, page)!.Value.Y.Should().BeApproximately(
                destinationOrigin.Y + (destination.Bounds.Height / 2), 1);
            (browse.TranslatePoint(default, page)!.Value.X - destinationOrigin.X - destination.Bounds.Width)
                .Should().BeInRange(0, 7);
            timeout.FormatString.Should().Be("N0");
            timeout.TextAlignment.Should().Be(TextAlignment.Right);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Showing_read_only_git_config_should_clear_the_editor_text_selection()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        repository.Module.SetSetting("core.editor", "editor command");
        repository.Module.SetSetting("core.autocrlf", "false");
        using CommonLogic logic = new(repository.Module);
        GitUI.GitUICommands commands = new(EmptyServiceProvider.Instance, repository.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        using GitConfigSettingsPage page = SettingsPageBase.Create<GitConfigSettingsPage>(host, commands);
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        header.FindControl<RadioButton>("EffectiveRB")!.IsChecked = true;
        Window window = new() { Content = header, Width = 900, Height = 640 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            ComboBox combo = page.FindControl<ComboBox>("GlobalEditor")!;
            TextBox editor = combo.GetVisualDescendants().OfType<TextBox>()
                .Single(part => part.Name == "PART_EditableTextBox");
            Border frame = combo.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Background");
            editor.Text.Should().Be("editor command");
            page.ReadOnly.Should().BeTrue();
            RadioButton checkedLineEnding = page.FindControl<RadioButton>("globalAutoCrlfFalse")!;
            RadioButton uncheckedLineEnding = page.FindControl<RadioButton>("globalAutoCrlfTrue")!;
            checkedLineEnding.IsChecked.Should().BeTrue();
            checkedLineEnding.IsEffectivelyEnabled.Should().BeFalse();
            checkedLineEnding.Background.Should().NotBe(uncheckedLineEnding.Background);
            frame.BorderThickness.Should().Be(new Thickness(1));
            editor.Margin.Should().Be(new Thickness(1));
            editor.SelectionStart = 0;
            editor.SelectionEnd = editor.Text!.Length;

            page.OnPageShown();
            Dispatcher.UIThread.RunJobs();

            editor.SelectionStart.Should().Be(editor.Text.Length);
            editor.SelectionEnd.Should().Be(editor.Text.Length);
            editor.Text.Should().Be("editor command");

            header.FindControl<RadioButton>("LocalRB")!.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            page.ReadOnly.Should().BeFalse();
            editor.Margin.Should().Be(default(Thickness));
            combo.Text = "editable command";
            Dispatcher.UIThread.RunJobs();
            editor.Text.Should().Be("editable command");
            editor.SelectionStart = 0;
            editor.SelectionEnd = 4;
            page.OnPageShown();
            Dispatcher.UIThread.RunJobs();
            editor.SelectionStart.Should().Be(0);
            editor.SelectionEnd.Should().Be(4);
            editor.Text.Should().Be("editable command");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Git_config_pages_should_expose_the_original_editable_fields_and_tri_state_options()
    {
        GitConfigSettingsPage configPage = new();
        GitConfigSettingsPageTestSupport.Accessor config = configPage.GetTestAccessor();
        GitConfigAdvancedSettingsPage advancedPage = new();

        config.Editor.IsEditable.Should().BeTrue();
        config.CredentialHelper.IsEditable.Should().BeTrue();
        config.MergeTool.IsEditable.Should().BeTrue();
        config.DiffTool.IsEditable.Should().BeTrue();
        config.AutoCrlfOptions.Should().HaveCount(4);
        config.MergeTool.Items.Should().NotBeEmpty();
        config.DiffTool.Items.Should().NotBeEmpty();

        IReadOnlyList<ComboBox> advancedSettings = advancedPage.GetTestAccessor().Settings;
        advancedSettings.Should().HaveCount(12);
        advancedSettings.Should().OnlyContain(comboBox => comboBox.IsEditable);
        advancedSettings[0].Items.Cast<string>().Should().Equal("", "false", "true", "only");
        advancedSettings[1].Items.Cast<string>().Should().Equal("", "false", "true", "merges", "interactive");
        advancedSettings[9].Items.Cast<string>().Should().Equal("", "no", "normal", "all");
    }

    [AvaloniaTest]
    public void GitConfigAdvancedSettingsPage_should_open_documentation_on_click_release()
    {
        using GitConfigAdvancedSettingsPage page = new();
        System.Reflection.FieldInfo shellField = typeof(WinFormsShims.ShimHost).GetField(
            "_osShell", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        object? previousShell = shellField.GetValue(null);
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        const string url = "https://git-scm.com/docs/git-config#Documentation/git-config.txt-pullff";
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;

        try
        {
            Grid layout = page.FindControl<Grid>("tlpnlMain")!;
            Button help = layout.Children.Single(control => control.Name == "picpullff").Should().BeOfType<Button>().Subject;
            Label setting = page.FindControl<Label>("lblPullFF")!;
            string? settingName = setting.Content?.ToString();
            settingName.Should().NotBeNullOrWhiteSpace();
            AutomationProperties.GetName(help).Should().Be(settingName);
            help.ClickMode.Should().Be(ClickMode.Release);
            help.Focusable.Should().BeFalse();
            shell.DidNotReceive().TryLaunch(Arg.Any<string>(), Arg.Any<WinFormsShims.OsShellLaunchKind>());

            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            shellField.SetValue(null, previousShell);
        }
    }

    [AvaloniaTest]
    public void GitConfigAdvancedSettingsPage_should_load_save_and_unset_the_cache_and_monitor_in_local_config()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        repository.Module.SetSetting("core.untrackedcache", "keep");
        repository.Module.SetSetting("core.fsmonitor", "false");

        using CommonLogic logic = new(repository.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        GitUI.GitUICommands commands = new(EmptyServiceProvider.Instance, repository.Module);
        using GitConfigAdvancedSettingsPage page = SettingsPageBase.Create<GitConfigAdvancedSettingsPage>(host, commands);
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        header.FindControl<RadioButton>("LocalRB")!.IsChecked = true;

        IReadOnlyList<ComboBox> options = page.GetTestAccessor().Settings;
        ComboBox cache = options.SingleOrDefault(box => box.Name == "_NO_TRANSLATE_cbxcoreuntrackedcache")
            .Should().BeOfType<ComboBox>().Subject;
        ComboBox monitor = options.SingleOrDefault(box => box.Name == "_NO_TRANSLATE_cbxcorefsmonitor")
            .Should().BeOfType<ComboBox>().Subject;
        cache.Text.Should().Be("keep");
        monitor.Text.Should().Be("false");
        cache.Items.Cast<string>().Should().Equal("", "false", "true", "keep");
        monitor.Items.Cast<string>().Should().Equal("", "false", "true");

        cache.Text = "true";
        monitor.Text = "hooks/fsmonitor";
        page.SaveSettings();

        GitConfigSettings local = new(repository.Module.GitExecutable, GitSettingLevel.Local);
        local.GetValue("core.untrackedcache").Should().Be("true");
        local.GetValue("core.fsmonitor").Should().Be("hooks/fsmonitor");

        cache.Text = "";
        monitor.Text = "";
        header.GetTestAccessor().Effective.IsChecked = true;

        local = new GitConfigSettings(repository.Module.GitExecutable, GitSettingLevel.Local);
        local.GetValue("core.untrackedcache").Should().BeNull();
        local.GetValue("core.fsmonitor").Should().BeNull();
        header.ReadOnly.Should().BeTrue();
    }

    [AvaloniaTest]
    public void DetailedSettingsPage_should_preserve_lazy_designer_edit_sizes()
    {
        using DetailedSettingsPage page = new();
        TextBox count = page.FindControl<TextBox>("nbMessages")!;
        TextBox prefix = page.FindControl<TextBox>("txtAiDiffPromptPrefix")!;
        TextBox suffix = page.FindControl<TextBox>("txtAiDiffPromptSuffix")!;
        Window window = new() { Width = 1140, Height = 670, Content = page };
        window.Show();
        try
        {
            foreach (double scale in new[] { 1d, 1.25, 1.5, 1d })
            {
                window.SetRenderScaling(scale);
                Dispatcher.UIThread.RunJobs();
                (count.Bounds.Width * scale).Should().BeApproximately(100, 0.01);
                (count.Bounds.Height * scale).Should().BeApproximately(WinFormsGraphicsTextMeasurer.GetFontHeight(count, scale) + 7, 0.01);
                (prefix.Bounds.Height * scale).Should().BeApproximately(80, 0.01);
                (suffix.Bounds.Height * scale).Should().BeApproximately(120, 0.01);
                count.IsEnabled = false;
                Dispatcher.UIThread.RunJobs();
                (count.Bounds.Height * scale).Should().BeApproximately(WinFormsGraphicsTextMeasurer.GetFontHeight(count, scale) + 7, 0.01);
                count.IsEnabled = true;
                Dispatcher.UIThread.RunJobs();
            }

            count.FontSize = 16;
            Dispatcher.UIThread.RunJobs();
            count.Bounds.Height.Should().BeApproximately(WinFormsGraphicsTextMeasurer.GetFontHeight(count) + 7, 0.01);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void DetailedSettingsPage_should_save_multiline_diff_prompts_and_restore_defaults()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        DistributedSettings local = logic.DistributedSettingsSet.LocalSettings;
        DetailedSettings.AiDiffPromptPrefix[local] = "Stored prefix";
        DetailedSettings.AiDiffPromptSuffix[local] = "Stored suffix";
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        GitUI.GitUICommands commands = new(EmptyServiceProvider.Instance, repository.Module);
        using DetailedSettingsPage page = SettingsPageBase.Create<DetailedSettingsPage>(host, commands);
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        header.FindControl<RadioButton>("LocalRB")!.IsChecked = true;

        TextBox prefix = page.FindControl<TextBox>("txtAiDiffPromptPrefix").Should().BeOfType<TextBox>().Subject;
        TextBox suffix = page.FindControl<TextBox>("txtAiDiffPromptSuffix").Should().BeOfType<TextBox>().Subject;
        prefix.AcceptsReturn.Should().BeTrue();
        suffix.AcceptsReturn.Should().BeTrue();
        prefix.Text.Should().Be("Stored prefix");
        suffix.Text.Should().Be("Stored suffix");

        string multilinePrefix = $"Review the diff.{Environment.NewLine}Focus on correctness.";
        string multilineSuffix = $"Summarize.{Environment.NewLine}List remaining questions.";
        prefix.Text = multilinePrefix;
        suffix.Text = multilineSuffix;
        page.SaveSettings();

        DetailedSettings.AiDiffPromptPrefix[local].Should().Be(multilinePrefix);
        DetailedSettings.AiDiffPromptSuffix[local].Should().Be(multilineSuffix);

        page.FindControl<Button>("btnAiDiffPromptDefault")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        prefix.Text.Should().Be(DetailedSettings.AiDiffPromptPrefix.DefaultValue);
        suffix.Text.Should().Be(DetailedSettings.AiDiffPromptSuffix.DefaultValue);
        DetailedSettings.AiDiffPromptPrefix[local].Should().Be(multilinePrefix);
        DetailedSettings.AiDiffPromptSuffix[local].Should().Be(multilineSuffix);
        header.GetTestAccessor().Effective.IsChecked = true;
        DetailedSettings.AiDiffPromptPrefix[local].Should().Be(DetailedSettings.AiDiffPromptPrefix.DefaultValue.Trim());
        DetailedSettings.AiDiffPromptSuffix[local].Should().Be(DetailedSettings.AiDiffPromptSuffix.DefaultValue.Trim());
    }

    [AvaloniaTest]
    public void Available_encodings_dialog_should_partition_encodings_without_duplicates()
    {
        FormAvailableEncodings form = new();
        ListBox included = form.FindControl<ListBox>("ListIncludedEncodings")!;
        ListBox availableList = form.FindControl<ListBox>("ListAvailableEncodings")!;

        included.Items.Cast<Encoding>().Select(encoding => encoding.WebName)
            .Should().OnlyHaveUniqueItems();
        availableList.Items.Cast<Encoding>().Select(encoding => encoding.WebName)
            .Should().OnlyHaveUniqueItems();
        included.Items.Cast<Encoding>().Select(encoding => encoding.WebName)
            .Intersect(availableList.Items.Cast<Encoding>().Select(encoding => encoding.WebName))
            .Should().BeEmpty();

        Encoding? available = availableList.Items.Cast<Encoding>().FirstOrDefault();
        if (available is not null)
        {
            availableList.SelectedItem = available;
            form.FindControl<Button>("ToLeft")!.IsEnabled.Should().BeTrue();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Available_encodings_should_keep_required_entries_and_only_persist_when_confirmed(bool accept)
    {
        Dictionary<string, Encoding> original = new(AppSettings.AvailableEncodings);
        AppSettings.AvailableEncodings.Clear();
        ASCIIEncoding required = new();
        AppSettings.AvailableEncodings.Add(required.WebName, required);
        try
        {
            using FormAvailableEncodings form = new();
            form.Show();
            Dispatcher.UIThread.RunJobs();
            ListBox included = form.FindControl<ListBox>("ListIncludedEncodings")!;
            ListBox available = form.FindControl<ListBox>("ListAvailableEncodings")!;
            Button include = form.FindControl<Button>("ToLeft")!;
            Button exclude = form.FindControl<Button>("ToRight")!;
            included.SelectedItem = required;
            exclude.IsEnabled.Should().BeFalse();

            Encoding optional = available.Items.Cast<Encoding>().Single(encoding => encoding.WebName == Encoding.UTF32.WebName);
            available.SelectedItem = optional;
            form.ClickControl(include);
            included.Items.Should().Contain(optional);
            included.SelectedItem.Should().Be(optional);
            form.ClickControl(exclude);
            available.Items.Should().Contain(optional);

            available.SelectedItem = optional;
            form.ClickControl(include);
            form.ClickControl(form.FindControl<Button>(accept ? "ButtonOk" : "ButtonCancel")!);

            AppSettings.AvailableEncodings.Keys.Should().Contain(Encoding.ASCII.WebName);
            AppSettings.AvailableEncodings.ContainsKey(optional.WebName).Should().Be(accept);
            form.DialogResult.Should().Be(accept ? WinFormsShims.DialogResult.OK : WinFormsShims.DialogResult.Cancel);
        }
        finally
        {
            AppSettings.AvailableEncodings.Clear();
            foreach ((string name, Encoding encoding) in original)
            {
                AppSettings.AvailableEncodings.Add(name, encoding);
            }
        }
    }

    [Test]
    public void Git_config_controller_should_prefer_an_existing_supplied_location()
    {
        GitConfigSettingsPageController controller = new();
        string temporaryDirectory = Path.GetTempPath();
        string temporaryFile = Path.GetTempFileName();
        try
        {
            string preferred = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(temporaryDirectory))!.EnsureTrailingPathSeparator();
            controller.GetInitialDirectory(temporaryFile, preferred).Should().Be(temporaryDirectory);
            controller.GetInitialDirectory(Path.Combine(temporaryDirectory, Guid.NewGuid().ToString("N"), "missing"), preferred)
                .Should().Be(preferred);
            controller.GetInitialDirectory(string.Empty, string.Empty)
                .Should().Be(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        }
        finally
        {
            File.Delete(temporaryFile);
        }
    }

    [AvaloniaTest]
    public void Git_config_surfaces_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        GitConfigSettingsPage config = new();
        GitConfigAdvancedSettingsPage advanced = new();
        FormAvailableEncodings encodings = new();

        config.AddTranslationItems(translation);
        advanced.AddTranslationItems(translation);
        encodings.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(GitConfigSettingsPage), "label3", "Text", "User name");
        translation.Received(1).AddTranslationItem(
            nameof(GitConfigSettingsPage), "globalAutoCrlfNotSet", "Text", "Not set");
        translation.Received(1).AddTranslationItem(
            nameof(GitConfigAdvancedSettingsPage), "lblPullRebase", "Text", "Rebase local branch when pulling (instead of merge)");
        translation.Received(1).AddTranslationItem(
            nameof(GitConfigAdvancedSettingsPage), "lblCoreUntrackedCache", "Text", "Cache the untracked files in the index");
        translation.Received(1).AddTranslationItem(
            nameof(GitConfigAdvancedSettingsPage), "lblCoreFsMonitor", "Text", "Run a file system monitor daemon per working directory");
        translation.Received(1).AddTranslationItem(
            nameof(FormAvailableEncodings), "lAvaolableEncodings", "Text", "Available:");
    }

    [AvaloniaTest]
    public void FormSettings_should_show_the_git_introduction_when_the_git_root_is_selected()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        GitRootIntroductionPage introduction = accessor.SettingsTreeView.SettingsPages
            .OfType<GitRootIntroductionPage>()
            .Single();

        form.GotoPage(GitSettingsGroup.GetPageReference());

        accessor.CurrentPage.Should().BeSameAs(introduction);
        introduction.GetTitle().Should().Be("Git Settings");
    }

    [AvaloniaTest]
    public void Git_root_introduction_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        GitRootIntroductionPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(GitRootIntroductionPage), "label1", "Text", "Select one of the subnodes to view or edit the Git settings");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_appearance_and_keep_colors_beneath_its_page_reference()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        AppearanceSettingsPage appearance = accessor.SettingsTreeView.SettingsPages
            .OfType<AppearanceSettingsPage>()
            .Single();

        form.GotoPage(AppearanceSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(appearance);
        accessor.SettingsTreeView.SettingsPages.OfType<ColorsSettingsPage>().Should().ContainSingle();
        appearance.GetTitle().Should().Be("Appearance");
    }

    [AvaloniaTest]
    public void Appearance_settings_should_align_fields_with_the_widest_spanning_caption()
    {
        using FormSettings form = new();
        form.Show();
        try
        {
            form.GotoPage(AppearanceSettingsPage.GetPageReference());
            Dispatcher.UIThread.RunJobs();
            form.UpdateLayout();

            SettingsPageHeader header = form.GetTestAccessor().CurrentPage.Should().BeOfType<SettingsPageHeader>().Which;
            AppearanceSettingsPage page = header.GetTestAccessor().Page.Should().BeOfType<AppearanceSettingsPage>().Which;
            ComboBox truncate = page.FindControl<ComboBox>("truncatePathMethod")!;
            ComboBox avatar = page.FindControl<ComboBox>("AvatarProvider")!;
            ComboBox language = page.FindControl<ComboBox>("Language")!;
            double valueLeft = truncate.TranslatePoint(default, page)!.Value.X;
            avatar.TranslatePoint(default, page)!.Value.X.Should().Be(valueLeft);
            language.TranslatePoint(default, page)!.Value.X.Should().Be(valueLeft);
            avatar.Bounds.Width.Should().Be(truncate.Bounds.Width);
            language.Bounds.Width.Should().Be(truncate.Bounds.Width);

            CheckBox showBranchName = page.FindControl<CheckBox>("chkShowRepoCurrentBranch")!;
            Grid.GetColumnSpan(showBranchName).Should().Be(2);
            showBranchName.Measure(Size.Infinity);
            Grid general = page.FindControl<Grid>("tlpnlGeneral")!;
            (general.ColumnDefinitions[0].ActualWidth + general.ColumnDefinitions[1].ActualWidth)
                .Should().BeGreaterThanOrEqualTo(showBranchName.DesiredSize.Width);
        }
        finally
        {
            form.Close();
        }
    }

    [AvaloniaTest]
    public async Task Appearance_settings_should_map_general_and_avatar_values()
    {
        bool originalRelativeDate = AppSettings.RelativeDate;
        bool originalRepositoryBranch = AppSettings.ShowRepoCurrentBranch;
        bool originalVisualStudioBranch = AppSettings.ShowCurrentBranchInVisualStudio;
        bool originalAutoScale = AppSettings.EnableAutoScale;
        TruncatePathMethod originalTruncation = AppSettings.TruncatePathMethod;
        string originalTranslation = AppSettings.Translation;
        string originalDictionary = AppSettings.Dictionary;
        AvatarProvider originalAvatarProvider = AppSettings.AvatarProvider;
        AvatarFallbackType originalFallback = AppSettings.AvatarFallbackType;
        string originalAvatarTemplate = AppSettings.CustomAvatarTemplate;
        bool originalShowAvatarColumn = AppSettings.ShowAuthorAvatarColumn;
        bool originalShowAvatarInCommitInfo = AppSettings.ShowAuthorAvatarInCommitInfo;
        int originalAvatarCacheDays = AppSettings.AvatarImageCacheDays;
        IAvatarCacheCleaner cacheCleaner = Substitute.For<IAvatarCacheCleaner>();
        cacheCleaner.ClearCacheAsync().Returns(Task.CompletedTask);
        try
        {
            AppSettings.RelativeDate.Value = true;
            AppSettings.ShowRepoCurrentBranch.Value = false;
            AppSettings.ShowCurrentBranchInVisualStudio = true;
            AppSettings.EnableAutoScale.Value = false;
            AppSettings.TruncatePathMethod.Value = TruncatePathMethod.TrimStart;
            AppSettings.Translation.Value = "English";
            AppSettings.Dictionary = "none";
            AppSettings.ShowAuthorAvatarColumn.Value = true;
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = false;
            AppSettings.AvatarImageCacheDays.Value = 23;
            AppSettings.AvatarProvider.Value = AvatarProvider.Default;
            AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;

            IServiceProvider services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IAvatarCacheCleaner)).Returns(cacheCleaner);
            AppearanceSettingsPage page = new(services);
            page.LoadSettings();
            AppearanceSettingsPageTestSupport.Accessor accessor = page.GetTestAccessor();
            accessor.ShowRelativeDate.IsChecked.Should().BeTrue();
            accessor.ShowRepositoryBranch.IsChecked.Should().BeFalse();
            accessor.ShowVisualStudioBranch.IsChecked.Should().BeTrue();
            accessor.ShowVisualStudioBranch.IsVisible.Should().Be(OperatingSystem.IsWindows());
            accessor.EnableAutoScale.IsChecked.Should().BeFalse();
            accessor.TruncatePathMethod.SelectedIndex.Should().Be(2);
            accessor.AuthorImages.IsVisible.Should().BeTrue();
            accessor.ShowAvatarInCommitGraph.IsChecked.Should().BeTrue();
            accessor.ShowAvatarInCommitInfo.IsChecked.Should().BeFalse();
            accessor.CacheDays.Value.Should().Be(23);

            accessor.ShowRelativeDate.IsChecked = false;
            accessor.ShowRepositoryBranch.IsChecked = true;
            accessor.ShowVisualStudioBranch.IsChecked = false;
            accessor.EnableAutoScale.IsChecked = true;
            accessor.TruncatePathMethod.SelectedIndex = 3;
            accessor.ShowAvatarInCommitGraph.IsChecked = false;
            accessor.ShowAvatarInCommitInfo.IsChecked = true;
            accessor.CacheDays.Value = 41;
            accessor.AvatarProvider.SelectedIndex = Array.IndexOf(Enum.GetValues<AvatarProvider>(), AvatarProvider.None);
            accessor.AvatarFallback.SelectedIndex = Array.IndexOf(Enum.GetValues<AvatarFallbackType>(), AvatarFallbackType.Retro);
            page.SaveSettings();

            AppSettings.RelativeDate.Value.Should().BeFalse();
            AppSettings.ShowRepoCurrentBranch.Value.Should().BeTrue();
            AppSettings.ShowCurrentBranchInVisualStudio.Should().Be(!OperatingSystem.IsWindows());
            AppSettings.EnableAutoScale.Value.Should().BeTrue();
            AppSettings.TruncatePathMethod.Value.Should().Be(TruncatePathMethod.FileNameOnly);
            AppSettings.ShowAuthorAvatarColumn.Value.Should().BeFalse();
            AppSettings.ShowAuthorAvatarInCommitInfo.Value.Should().BeTrue();
            AppSettings.AvatarImageCacheDays.Value.Should().Be(41);
            AppSettings.AvatarProvider.Value.Should().Be(AvatarProvider.None);
            AppSettings.AvatarFallbackType.Value.Should().Be(AvatarFallbackType.Retro);
            AppSettings.CustomAvatarTemplate.Value.Should().Be(originalAvatarTemplate);
        }
        finally
        {
            try
            {
                // Keep the real save callback tracked while isolating its external cache side effects.
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
                await GitUI.ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                await cacheCleaner.Received(1).ClearCacheAsync();
            }
            finally
            {
                AppSettings.RelativeDate.Value = originalRelativeDate;
                AppSettings.ShowRepoCurrentBranch.Value = originalRepositoryBranch;
                AppSettings.ShowCurrentBranchInVisualStudio = originalVisualStudioBranch;
                AppSettings.EnableAutoScale.Value = originalAutoScale;
                AppSettings.TruncatePathMethod.Value = originalTruncation;
                AppSettings.Translation.Value = originalTranslation;
                AppSettings.Dictionary = originalDictionary;
                AppSettings.AvatarProvider.Value = originalAvatarProvider;
                AppSettings.AvatarFallbackType.Value = originalFallback;
                AppSettings.CustomAvatarTemplate.Value = originalAvatarTemplate;
                AppSettings.ShowAuthorAvatarColumn.Value = originalShowAvatarColumn;
                AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatarInCommitInfo;
                AppSettings.AvatarImageCacheDays.Value = originalAvatarCacheDays;
                AvatarService.UpdateAvatarProvider();
            }
        }
    }

    [AvaloniaTest]
    [TestCase("GitExtensions.Avalonia")]
    [TestCase("dotnet")]
    public void Appearance_settings_should_load_and_list_dictionaries_under_the_native_launchers(string launcher)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The extensionless launchers are used on Unix.");
        }

        using AppSettingsTestScope settings = new();
        AppSettings.Dictionary = "en-US";
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string originalPath = settingsAccessor.ApplicationExecutablePath;
        settingsAccessor.ApplicationExecutablePath = Path.Combine(Path.GetTempPath(), launcher);
        AppearanceSettingsPage page = new();
        using InitializedTestForm window = new() { Content = page };
        try
        {
            window.Show();
            page.LoadSettings();
            ComboBox dictionary = page.FindControl<ComboBox>("Dictionary")!;
            dictionary.SelectedItem.Should().Be("en-US");

            dictionary.IsDropDownOpen = true;
            Dispatcher.UIThread.RunJobs();
            dictionary.Items.OfType<string>().Should().Contain("en-US");
            dictionary.SelectedItem.Should().Be("en-US");
            dictionary.IsDropDownOpen = false;
        }
        finally
        {
            settingsAccessor.ApplicationExecutablePath = originalPath;
        }
    }

    [AvaloniaTest]
    public void Appearance_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        AppearanceSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(AppearanceSettingsPage), "gbGeneral", "Text", "&General");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceSettingsPage), "truncatePathMethod", "Item0", "None");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceSettingsPage), "lblLanguage", "Text", "Language (restart required)");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceSettingsPage), "ShowAuthorAvatarInCommitGraph", "Text", "Show author's avatar column in the commit graph");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_sorting_beneath_appearance_and_navigate_to_it()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        SortingSettingsPage sorting = accessor.SettingsTreeView.SettingsPages
            .OfType<SortingSettingsPage>()
            .Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem appearanceNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is AppearanceSettingsPage);
        appearanceNode.Items
            .OfType<TreeViewItem>()
            .Select(node => node.Tag)
            .Should().ContainInOrder(sorting, accessor.SettingsTreeView.SettingsPages.OfType<ColorsSettingsPage>().Single());

        form.GotoPage(SortingSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(sorting);
        sorting.GetTitle().Should().Be("Sorting");
    }

    [AvaloniaTest]
    public void Sorting_settings_should_preserve_enum_order_and_roundtrip_all_values()
    {
        RevisionSortOrder originalRevisionSort = AppSettings.RevisionSortOrder.Value;
        GitRefsSortBy originalRefsSortBy = AppSettings.RefsSortBy;
        GitRefsSortOrder originalRefsSortOrder = AppSettings.RefsSortOrder;
        string originalPrioritizedBranches = AppSettings.PrioritizedBranchNames;
        string originalPrioritizedRemotes = AppSettings.PrioritizedRemoteNames;
        try
        {
            AppSettings.RevisionSortOrder.Value = RevisionSortOrder.AuthorDate;
            AppSettings.RefsSortBy.Value = GitRefsSortBy.refname;
            AppSettings.RefsSortOrder.Value = GitRefsSortOrder.Ascending;
            AppSettings.PrioritizedBranchNames.Value = "main;release/.*";
            AppSettings.PrioritizedRemoteNames.Value = "upstream;origin";

            SortingSettingsPage page = new();
            page.LoadSettings();
            ComboBox revisionsSortBy = page.FindControl<ComboBox>("_NO_TRANSLATE_cmbRevisionsSortBy")!;
            ComboBox branchesSortBy = page.FindControl<ComboBox>("_NO_TRANSLATE_cmbBranchesSortBy")!;
            ComboBox branchesOrder = page.FindControl<ComboBox>("_NO_TRANSLATE_cmbBranchesOrder")!;
            TextBox prioritizedBranchNames = page.FindControl<TextBox>("txtPrioBranchNames")!;
            TextBox prioritizedRemoteNames = page.FindControl<TextBox>("txtPrioRemoteNames")!;
            revisionsSortBy.SelectedIndex.Should().Be((int)RevisionSortOrder.AuthorDate);
            branchesSortBy.SelectedIndex.Should().Be((int)GitRefsSortBy.refname);
            branchesOrder.SelectedIndex.Should().Be((int)GitRefsSortOrder.Ascending);
            prioritizedBranchNames.Text.Should().Be("main;release/.*");
            prioritizedRemoteNames.Text.Should().Be("upstream;origin");
            DisplayedItems(revisionsSortBy).Should().Equal("GitDefault", "AuthorDate", "Topology");
            DisplayedItems(branchesSortBy).Should().Equal(
                "Git default",
                "Author date",
                "Committer date",
                "Creator date",
                "Tagger date",
                "Alpha-numeric",
                "Version",
                "Object size",
                "Originating remote");
            DisplayedItems(branchesOrder).Should().Equal("A ↓ Z", "Z ↑ A");

            revisionsSortBy.SelectedIndex = (int)RevisionSortOrder.Topology;
            branchesSortBy.SelectedIndex = (int)GitRefsSortBy.upstream;
            branchesOrder.SelectedIndex = (int)GitRefsSortOrder.Descending;
            prioritizedBranchNames.Text = "develop;feature/.*";
            prioritizedRemoteNames.Text = "origin;company";
            page.SaveSettings();

            AppSettings.RevisionSortOrder.Value.Should().Be(RevisionSortOrder.Topology);
            AppSettings.RefsSortBy.Value.Should().Be(GitRefsSortBy.upstream);
            AppSettings.RefsSortOrder.Value.Should().Be(GitRefsSortOrder.Descending);
            AppSettings.PrioritizedBranchNames.Value.Should().Be("develop;feature/.*");
            AppSettings.PrioritizedRemoteNames.Value.Should().Be("origin;company");
        }
        finally
        {
            AppSettings.RevisionSortOrder.Value = originalRevisionSort;
            AppSettings.RevisionSortOrder.Save();
            AppSettings.RefsSortBy.Value = originalRefsSortBy;
            AppSettings.RefsSortOrder.Value = originalRefsSortOrder;
            AppSettings.PrioritizedBranchNames.Value = originalPrioritizedBranches;
            AppSettings.PrioritizedRemoteNames.Value = originalPrioritizedRemotes;
        }
    }

    private static IEnumerable<string?> DisplayedItems(ComboBox comboBox)
        => comboBox.Items.Select(item => (comboBox.ItemTemplate!.Build(item) as TextBlock)?.Text);

    [AvaloniaTest]
    public void Sorting_settings_should_preserve_original_translation_keys_and_help_text()
    {
        const string remoteTooltip = "Regex to prioritize remote names in the left panel and commit info.\nThe remotes matching the pattern will be shown before the others.\nSeparate the priorities with ';'.";
        ITranslation translation = Substitute.For<ITranslation>();
        SortingSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(SortingSettingsPage), "gbGeneral", "Text", "Sorting");
        translation.Received(1).AddTranslationItem(
            nameof(SortingSettingsPage), "lblBranchesSortBy", "Text", "Sort branches by");
        translation.Received(1).AddTranslationItem(
            nameof(SortingSettingsPage), "_revisionSortWarningTooltip", "Text", "Sorting revisions may delay rendering of the revision graph.");
        translation.Received(1).AddTranslationItem(
            nameof(SortingSettingsPage),
            "_prioRemoteNamesTooltip",
            "Text",
            Arg.Is<string>(text => text.ReplaceLineEndings("\n") == remoteTooltip));

        Control revisionSortOrderHelp = page.FindControl<Control>("RevisionSortOrderHelp")!;
        Control prioBranchNamesHelp = page.FindControl<Control>("PrioBranchNamesHelp")!;
        Control prioRemoteNamesHelp = page.FindControl<Control>("PrioRemoteNamesHelp")!;
        ToolTip.GetTip(revisionSortOrderHelp)
            .Should().BeOfType<TextBlock>().Which.Text.Should().Be("Sorting revisions may delay rendering of the revision graph.");
        ToolTip.GetTip(prioBranchNamesHelp)
            .Should().BeOfType<TextBlock>().Which.Text.Should().Contain("prioritize branch names");
        ToolTip.GetTip(prioRemoteNamesHelp)
            .Should().BeOfType<TextBlock>().Which.Text.Should().Contain("prioritize remote names");
    }

    [AvaloniaTest]
    [TestCase("RevisionSortOrderHelp", "sorting-sort-author-date")]
    [TestCase("PrioBranchNamesHelp", "sorting-sort-prioritized-branches")]
    [TestCase("PrioRemoteNamesHelp", "sorting-sort-prioritized-remotes")]
    public void Sorting_settings_should_open_the_original_help_section(string controlName, string section)
    {
        WinFormsShims.IOsShell originalShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        string url = GitUI.UserManual.UserManual.UrlFor("settings", section);
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        SortingSettingsPage page = new();
        Window window = new() { Width = 740, Height = 410, Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.ClickControl(page.FindControl<Control>(controlName)!);

            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            window.Close();
            WinFormsShims.ShimHost.OsShell = originalShell;
        }
    }

    [AvaloniaTest]
    [TestCase("pictureAvatarHelp", "author-images-avatar-fallback")]
    [TestCase("avatarProviderHelp", "author-images-avatar-provider")]
    public void Avatar_settings_should_open_the_corresponding_help_section(string controlName, string section)
    {
        using AppearanceSettingsPage page = new();
        WinFormsShims.IOsShell original = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        string url = GitUI.UserManual.UserManual.UrlFor("settings", section);
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            page.FindControl<Button>(controlName)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = original;
        }
    }

    [AvaloniaTest]
    public void Git_settings_should_offer_the_download_link_and_shell_picker_only_on_Windows()
    {
        using GitSettingsPage page = new();
        Button browse = page.FindControl<Button>("BrowseLinuxToolsDir")!;
        Button download = page.FindControl<Button>("downloadGitForWindows")!;
        browse.IsVisible.Should().Be(OperatingSystem.IsWindows());
        download.IsVisible.Should().Be(OperatingSystem.IsWindows());
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        WinFormsShims.IOsShell original = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        const string url = "https://github.com/gitextensions/gitextensions/wiki/Application-Dependencies#git";
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        try
        {
            WinFormsShims.ShimHost.OsShell = shell;
            download.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            WinFormsShims.ShimHost.OsShell = original;
        }
    }

    [AvaloniaTest]
    public void Settings_link_should_keep_its_original_text_range_and_use_its_manual_anchor()
    {
        WinFormsShims.IOsShell originalShell = WinFormsShims.ShimHost.OsShell;
        WinFormsShims.IOsShell shell = Substitute.For<WinFormsShims.IOsShell>();
        string url = GitUI.UserManual.UserManual.UrlFor("settings", "sorting");
        shell.TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri).Returns(true);
        WinFormsShims.ShimHost.OsShell = shell;
        SettingsLinkLabel control = new()
        {
            Text = "Open settings now",
            LinkArea = (5, 8),
            ManualSectionAnchorName = "sorting",
        };
        Window window = new() { Width = 400, Height = 130, Content = control };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Button link = control.FindControl<Button>("linkLabel")!;
            Button info = control.FindControl<Button>("pictureBox")!;
            int linkClicks = 0;
            control.LinkClicked += (_, _) => linkClicks++;
            control.FindControl<TextBlock>("linkLabelPrefix")!.Text.Should().Be("Open ");
            link.Content.Should().Be("settings");
            control.FindControl<TextBlock>("linkLabelSuffix")!.Text.Should().Be(" now");
            info.IsVisible.Should().BeFalse();

            window.ClickControl(link);
            linkClicks.Should().Be(1);
            shell.DidNotReceiveWithAnyArgs().TryLaunch(default!, default);

            control.ToolTipText = "More information";
            Dispatcher.UIThread.RunJobs();
            info.IsVisible.Should().BeTrue();
            window.ClickControl(info);
            shell.Received(1).TryLaunch(url, WinFormsShims.OsShellLaunchKind.OpenUri);
        }
        finally
        {
            window.Close();
            WinFormsShims.ShimHost.OsShell = originalShell;
        }
    }

    [AvaloniaTest]
    public void FormSettings_should_register_fonts_after_colors_beneath_appearance_and_navigate_to_it()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        AppearanceFontsSettingsPage fonts = accessor.SettingsTreeView.SettingsPages
            .OfType<AppearanceFontsSettingsPage>()
            .Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem appearanceNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is AppearanceSettingsPage);
        appearanceNode.Items
            .OfType<TreeViewItem>()
            .Select(node => node.Tag)
            .Should().ContainInOrder(
                accessor.SettingsTreeView.SettingsPages.OfType<SortingSettingsPage>().Single(),
                accessor.SettingsTreeView.SettingsPages.OfType<ColorsSettingsPage>().Single(),
                fonts);

        form.GotoPage(AppearanceFontsSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(fonts);
        fonts.GetTitle().Should().Be("Fonts");
    }

    [AvaloniaTest]
    public void Appearance_font_settings_should_roundtrip_fonts_and_end_of_line_marker_style()
    {
        WinFormsShims.Font originalDiffFont = AppSettings.FixedWidthFont;
        WinFormsShims.Font originalApplicationFont = AppSettings.Font;
        WinFormsShims.Font originalCommitFont = AppSettings.CommitFont;
        WinFormsShims.Font originalMonospaceFont = AppSettings.MonospaceFont;
        bool originalShowEolMarkerAsGlyph = AppSettings.ShowEolMarkerAsGlyph;
        try
        {
            AppSettings.FixedWidthFont = new WinFormsShims.Font("Consolas", 10, WinFormsShims.FontStyle.Bold);
            AppSettings.Font = new WinFormsShims.Font("Segoe UI", 9);
            AppSettings.CommitFont = new WinFormsShims.Font("Arial", 11, WinFormsShims.FontStyle.Italic);
            AppSettings.MonospaceFont = new WinFormsShims.Font("Courier New", 12);
            AppSettings.ShowEolMarkerAsGlyph.Value = true;

            AppearanceFontsSettingsPage page = new();
            page.LoadSettings();
            AppearanceFontsSettingsPageTestSupport.Accessor accessor = page.GetTestAccessor();
            accessor.DiffFont.Content.Should().Be("Consolas, 10");
            accessor.DiffFont.FontWeight.Should().Be(FontWeight.Bold);
            accessor.ApplicationFont.Content.Should().Be("Segoe UI, 9");
            accessor.CommitFont.Content.Should().Be("Arial, 11");
            accessor.CommitFont.FontStyle.Should().Be(FontStyle.Italic);
            accessor.MonospaceFont.Content.Should().Be("Courier New, 12");
            accessor.ShowEolMarkerAsGlyph.IsChecked.Should().BeTrue();
            accessor.DiffDialogFixedPitchOnly.Should().BeTrue();

            WinFormsShims.Font savedDiff = new("Cascadia Mono", 13, WinFormsShims.FontStyle.Italic);
            WinFormsShims.Font savedApplication = new("Tahoma", 10, WinFormsShims.FontStyle.Bold);
            WinFormsShims.Font savedCommit = new("Verdana", 14);
            WinFormsShims.Font savedMonospace = new(
                "Lucida Console",
                15,
                WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
            accessor.SetFonts(savedDiff, savedApplication, savedCommit, savedMonospace);
            accessor.ShowEolMarkerAsGlyph.IsChecked = false;
            page.SaveSettings();

            AppSettings.FixedWidthFont.Name.Should().Be(savedDiff.Name);
            AppSettings.FixedWidthFont.Size.Should().Be(savedDiff.Size);
            AppSettings.FixedWidthFont.Style.Should().Be(savedDiff.Style);
            AppSettings.Font.Name.Should().Be(savedApplication.Name);
            AppSettings.Font.Size.Should().Be(savedApplication.Size);
            AppSettings.Font.Style.Should().Be(savedApplication.Style);
            AppSettings.CommitFont.Name.Should().Be(savedCommit.Name);
            AppSettings.CommitFont.Size.Should().Be(savedCommit.Size);
            AppSettings.CommitFont.Style.Should().Be(savedCommit.Style);
            AppSettings.MonospaceFont.Name.Should().Be(savedMonospace.Name);
            AppSettings.MonospaceFont.Size.Should().Be(savedMonospace.Size);
            AppSettings.MonospaceFont.Style.Should().Be(savedMonospace.Style);
            AppSettings.ShowEolMarkerAsGlyph.Value.Should().BeFalse();
        }
        finally
        {
            AppSettings.FixedWidthFont = originalDiffFont;
            AppSettings.Font = originalApplicationFont;
            AppSettings.CommitFont = originalCommitFont;
            AppSettings.MonospaceFont = originalMonospaceFont;
            AppSettings.ShowEolMarkerAsGlyph.Value = originalShowEolMarkerAsGlyph;
        }
    }

    [AvaloniaTest]
    public void Appearance_font_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        AppearanceFontsSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(AppearanceFontsSettingsPage), "gbFonts", "Text", "Fonts (restart required)");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceFontsSettingsPage), "label56", "Text", "Code font");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceFontsSettingsPage), "diffFontChangeButton", "Text", "font name");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceFontsSettingsPage), "ShowEolMarkerAsGlyph", "Text", "Show end-of-line markers as glyph instead of \"\\r\\n\" etc.");
        translation.Received(1).AddTranslationItem(
            nameof(AppearanceFontsSettingsPage), "label36", "Text", "Monospace font");
    }

    [AvaloniaTest]
    public void Font_dialog_should_build_the_selected_font_and_refresh_its_preview()
    {
        WinFormsShims.Font original = new("Arial", 9);
        FontDialogWindow dialog = new(original, fixedPitchOnly: false);
        FontDialogWindow.TestAccessor accessor = dialog.GetTestAccessor();

        accessor.FontFamily.Text = "Courier New";
        accessor.FontSize.Value = 13.5m;
        accessor.Bold.IsChecked = true;
        accessor.Italic.IsChecked = true;
        accessor.Accept();

        dialog.SelectedFont.Name.Should().Be("Courier New");
        dialog.SelectedFont.Size.Should().Be(13.5F);
        dialog.SelectedFont.Style.Should().Be(
            WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);
        accessor.Preview.FontFamily.Name.Should().Be("Courier New");
        accessor.Preview.FontWeight.Should().Be(FontWeight.Bold);
        accessor.Preview.FontStyle.Should().Be(FontStyle.Italic);
        dialog.DialogResult.Should().Be(WinFormsShims.DialogResult.OK);
    }

    [AvaloniaTest]
    public void Font_dialog_fixed_pitch_list_should_only_include_fixed_pitch_system_fonts()
    {
        IReadOnlyList<string> allFonts = FontDialog.GetSystemFontNames(fixedPitchOnly: false);
        IReadOnlyList<string> fixedPitchFonts = FontDialog.GetSystemFontNames(fixedPitchOnly: true);

        fixedPitchFonts.Should().OnlyContain(name => allFonts.Contains(name));
        fixedPitchFonts
            .Select(name => new FontFamily(name))
            .Should().OnlyContain(fontFamily => FontDialog.IsFixedPitch(fontFamily));
    }

    [AvaloniaTest]
    public void FormSettings_should_register_console_style_after_fonts_beneath_appearance_and_navigate_to_it()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        ConsoleStyleSettingsPage consoleStyle = accessor.SettingsTreeView.SettingsPages
            .OfType<ConsoleStyleSettingsPage>()
            .Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem appearanceNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is AppearanceSettingsPage);
        appearanceNode.Items
            .OfType<TreeViewItem>()
            .Select(node => node.Tag)
            .Should().ContainInOrder(
                accessor.SettingsTreeView.SettingsPages.OfType<SortingSettingsPage>().Single(),
                accessor.SettingsTreeView.SettingsPages.OfType<ColorsSettingsPage>().Single(),
                accessor.SettingsTreeView.SettingsPages.OfType<AppearanceFontsSettingsPage>().Single(),
                consoleStyle);

        form.GotoPage(ConsoleStyleSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(consoleStyle);
        consoleStyle.GetTitle().Should().Be("Console style");
    }

    [AvaloniaTest]
    public void Console_style_settings_should_map_emulator_theme_and_font_with_original_fallbacks()
    {
        string originalEmulator = AppSettings.ConsoleEmulatorName.Value;
        string originalStyle = AppSettings.ConEmuStyle.Value;
        WinFormsShims.Font? originalFont = AppSettings.ConEmuConsoleFont;
        try
        {
            IConsoleEmulator plainText = CreateConsoleEmulator("PlainText", "Plain text", []);
            IConsoleEmulator themed = CreateConsoleEmulator("Themed", "Themed console", ["Dark", "Light"]);
            IConsoleEmulatorsRegistry registry = Substitute.For<IConsoleEmulatorsRegistry>();
            registry.AvailableConsoleEmulators.Returns([plainText, themed]);
            IServiceProvider serviceProvider = Substitute.For<IServiceProvider>();
            serviceProvider.GetService(typeof(IConsoleEmulatorsRegistry)).Returns(registry);

            AppSettings.ConsoleEmulatorName.Value = "themed";
            AppSettings.ConEmuStyle.Value = "dark";
            AppSettings.ConEmuConsoleFont = new WinFormsShims.Font(
                "Courier New",
                11,
                WinFormsShims.FontStyle.Bold | WinFormsShims.FontStyle.Italic);

            ConsoleStyleSettingsPage page = new(serviceProvider);
            page.LoadSettings();
            ComboBox consoleEmulator = page.FindControl<ComboBox>("cboConsoleEmulator")!;
            ComboBox consoleStyle = page.FindControl<ComboBox>("_NO_TRANSLATE_cboStyle")!;
            Button consoleFont = page.FindControl<Button>("consoleFontChangeButton")!;
            Button consoleFontReset = page.FindControl<Button>("consoleFontResetButton")!;
            consoleEmulator.SelectedItem.Should().BeSameAs(themed);
            consoleStyle.Items.Cast<string>().Should().Equal("Default", "Dark", "Light");
            consoleStyle.SelectedItem.Should().Be("Dark");
            consoleStyle.IsEnabled.Should().BeTrue();
            consoleFont.Content.Should().Be("Courier New, 11");
            consoleFont.FontWeight.Should().Be(FontWeight.Bold);
            consoleFont.FontStyle.Should().Be(FontStyle.Italic);
            consoleFontReset.IsVisible.Should().BeTrue();

            consoleEmulator.SelectedItem = plainText;
            consoleStyle.Items.Cast<string>().Should().Equal("Default");
            consoleStyle.SelectedIndex.Should().Be(0);
            consoleStyle.IsEnabled.Should().BeFalse();
            WinFormsShims.Font savedFont = new("Cascadia Mono", 13.5F, WinFormsShims.FontStyle.Bold);
            AppSettings.ConEmuConsoleFont = savedFont;
            page.LoadSettings();
            consoleEmulator.SelectedItem = plainText;
            page.SaveSettings();

            AppSettings.ConsoleEmulatorName.Value.Should().Be("PlainText");
            AppSettings.ConEmuStyle.Value.Should().Be("Default");
            AppSettings.ConEmuConsoleFont.Should().NotBeNull();
            AppSettings.ConEmuConsoleFont!.Name.Should().Be(savedFont.Name);
            AppSettings.ConEmuConsoleFont.Size.Should().Be(savedFont.Size);
            AppSettings.ConEmuConsoleFont.Style.Should().Be(savedFont.Style);

            consoleFontReset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            consoleFont.Content.Should().Be("Console Default");
            consoleFontReset.IsVisible.Should().BeFalse();
            page.SaveSettings();
            AppSettings.ConEmuConsoleFont.Should().BeNull();
        }
        finally
        {
            AppSettings.ConsoleEmulatorName.Value = originalEmulator;
            AppSettings.ConEmuStyle.Value = originalStyle;
            AppSettings.ConEmuConsoleFont = originalFont;
        }
    }

    [AvaloniaTest]
    public void Console_style_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        ConsoleStyleSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "groupBoxConsoleSettings", "Text", "Console settings (restart required)");
        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "lblConsoleEmulator", "Text", "Console emulator");
        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "consoleFontChangeButton", "Text", "font name");
        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "_defaultThemeDisplayName", "Text", "Default");
        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "_consoleDefaultFontText", "Text", "Console Default");
        translation.Received(1).AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "consoleFontResetButton", "consoleFontToolTip", "Reset to default");
        translation.DidNotReceive().AddTranslationItem(
            nameof(ConsoleStyleSettingsPage), "consoleFontResetButton", "toolTip", Arg.Any<string>());
        Avalonia.Controls.ToolTip.GetTip(page.FindControl<Button>("consoleFontResetButton")!)
            .Should().Be("Reset to default");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_revision_links_before_build_server_integration()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        List<ISettingsPage> pages = accessor.SettingsTreeView.SettingsPages.ToList();
        RevisionLinksSettingsPage revisionLinks = pages
            .OfType<RevisionLinksSettingsPage>()
            .Single();
        BuildServerIntegrationSettingsPage buildServer = pages
            .OfType<BuildServerIntegrationSettingsPage>()
            .Single();

        pages.IndexOf(revisionLinks).Should().BeLessThan(pages.IndexOf(buildServer));

        form.GotoPage(RevisionLinksSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(revisionLinks);
        revisionLinks.GetTitle().Should().Be("Revision links");
    }

    [AvaloniaTest]
    public async Task Build_server_settings_should_preserve_pending_scopes_and_unavailable_provider()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        GitUI.GitUICommands commands = new(EmptyServiceProvider.Instance, repository.Module);
        BuildServerIntegrationSettingsPage page = SettingsPageBase.Create<BuildServerIntegrationSettingsPage>(host, commands);
        DistributedSettings local = logic.DistributedSettingsSet.LocalSettings;
        DistributedSettings distributed = logic.DistributedSettingsSet.DistributedSettings;
        const string unavailableProvider = "Unavailable test provider";
        BuildServerSettings.ServerName[local] = unavailableProvider;
        BuildServerSettings.IntegrationEnabled[local] = true;
        BuildServerSettings.ShowBuildResultPage[local] = false;
        BuildServerSettings.IntegrationEnabled[distributed] = false;
        BuildServerSettings.ShowBuildResultPage[distributed] = true;

        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        RadioButton localScope = header.FindControl<RadioButton>("LocalRB")!;
        RadioButton distributedScope = header.FindControl<RadioButton>("DistributedRB")!;
        BuildServerIntegrationSettingsPage.TestAccessor accessor = page.GetTestAccessor();
        ComboBox serverTypes = accessor.BuildServerType;
        TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        serverTypes.PropertyChanged += (_, args) =>
        {
            if (args.Property == InputElement.IsEnabledProperty && serverTypes.IsEnabled)
            {
                loaded.TrySetResult();
            }
        };

        Dictionary<Type, string> rememberedLayers = (Dictionary<Type, string>)typeof(SettingsPageHeader).GetField(
            "_lastSelectedLayerByPageType", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Type pageType = typeof(BuildServerIntegrationSettingsPage);
        rememberedLayers.TryGetValue(pageType, out string? previousLayer);
        try
        {
            localScope.IsChecked = true;
            page.SaveSettings();
            distributedScope.IsChecked = true;
            page.SaveSettings();
            localScope.IsChecked = true;
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            BuildServerSettings.ServerName[local].Should().Be(unavailableProvider);
            BuildServerSettings.IntegrationEnabled[local].Should().BeTrue();
            BuildServerSettings.ShowBuildResultPage[local].Should().BeFalse();
            BuildServerSettings.IntegrationEnabled[distributed].Should().BeFalse();
            BuildServerSettings.ShowBuildResultPage[distributed].Should().BeTrue();
            accessor.checkBoxEnableBuildServerIntegration.IsChecked.Should().BeTrue();
            accessor.checkBoxShowBuildResultPage.IsChecked.Should().BeFalse();
            serverTypes.SelectedIndex.Should().Be(-1);
            page.SaveSettings();
            BuildServerSettings.ServerName[local].Should().Be(unavailableProvider);
            serverTypes.SelectedIndex = 0;
            page.SaveSettings();
            BuildServerSettings.ServerName[local].Should().BeNull();
        }
        finally
        {
            if (previousLayer is null)
            {
                rememberedLayers.Remove(pageType);
            }
            else
            {
                rememberedLayers[pageType] = previousLayer;
            }
        }
    }

    [AvaloniaTest]
    public void Revision_links_settings_should_roundtrip_all_fields_and_editable_formats()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        DistributedSettings settings = logic.DistributedSettingsSet.LocalSettings;
        ExternalLinkDefinition original = new()
        {
            Name = "Original",
            Enabled = true,
            SearchPattern = "issue-(\\d+)",
            NestedSearchPattern = "\\d+",
            RemoteSearchPattern = "github",
            UseRemotesPattern = "origin",
            UseOnlyFirstRemote = true,
            SearchInParts = { ExternalLinkDefinition.RevisionPart.Message },
            RemoteSearchInParts = { ExternalLinkDefinition.RemotePart.URL },
            LinkFormats =
            {
                new ExternalLinkFormat
                {
                    Caption = "Issue {0}",
                    Format = "https://example.test/issues/{0}",
                },
            },
        };
        new ExternalLinksStorage().Save(settings, [original]);
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, repository.Module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();

        Window window = new()
        {
            Content = page.GuiControl,
            Width = 900,
            Height = 620,
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox[] formatEditors = accessor.Links
                .GetVisualDescendants()
                .OfType<TextBox>()
                .ToArray();
            formatEditors.Should().HaveCount(2);
            formatEditors[0].Text = "Ticket {0}";
            formatEditors[1].Text = "https://tracker.test/tickets/{0}";
            Dispatcher.UIThread.RunJobs();
            ExternalLinkDefinition selectedDefinition = accessor.SelectedDefinition
                ?? throw new InvalidOperationException("The revision-link definition was not selected.");
            selectedDefinition.LinkFormats.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new ExternalLinkFormat
                {
                    Caption = "Ticket {0}",
                    Format = "https://tracker.test/tickets/{0}",
                });

            accessor.Name.Text = "Updated";
            accessor.SearchPattern.Text = "ticket-(\\d+)";
            accessor.NestedPattern.Text = "(\\d+)";
            accessor.RemotePattern.Text = "tracker";
            accessor.UseRemotes.Text = "upstream|fork";
            accessor.Enabled.IsChecked = false;
            accessor.Message.IsChecked = false;
            accessor.LocalBranch.IsChecked = true;
            accessor.RemoteBranch.IsChecked = true;
            accessor.Url.IsChecked = false;
            accessor.PushUrl.IsChecked = true;
            accessor.OnlyFirstRemote.IsChecked = false;
            page.SaveSettings();

            ExternalLinkDefinition saved = new ExternalLinksStorage()
                .Load(settings)
                .Should()
                .ContainSingle()
                .Subject;
            saved.Name.Should().Be("Updated");
            saved.Enabled.Should().BeFalse();
            saved.SearchPattern.Should().Be("ticket-(\\d+)");
            saved.NestedSearchPattern.Should().Be("(\\d+)");
            saved.RemoteSearchPattern.Should().Be("tracker");
            saved.UseRemotesPattern.Should().Be("upstream|fork");
            saved.UseOnlyFirstRemote.Should().BeFalse();
            saved.SearchInParts.Should().BeEquivalentTo(
                [
                    ExternalLinkDefinition.RevisionPart.LocalBranches,
                    ExternalLinkDefinition.RevisionPart.RemoteBranches,
                ]);
            saved.RemoteSearchInParts.Should().BeEquivalentTo(
                [ExternalLinkDefinition.RemotePart.PushURL]);
            saved.LinkFormats.Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new ExternalLinkFormat
                {
                    Caption = "Ticket {0}",
                    Format = "https://tracker.test/tickets/{0}",
                });
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Revision_links_settings_should_add_and_remove_categories_and_formats()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, repository.Module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();

        accessor.Categories.ItemCount.Should().Be(0);

        accessor.AddCategory();

        ExternalLinkDefinition definition = accessor.SelectedDefinition
            ?? throw new InvalidOperationException("The new revision-link definition was not selected.");
        definition.Name.Should().Be("<new>");
        definition.Enabled.Should().BeTrue();
        definition.UseRemotesPattern.Should().Be("upstream|origin");
        definition.UseOnlyFirstRemote.Should().BeTrue();
        definition.SearchInParts.Should().BeEquivalentTo(
            [ExternalLinkDefinition.RevisionPart.Message]);
        definition.RemoteSearchInParts.Should().BeEquivalentTo(
            [ExternalLinkDefinition.RemotePart.URL]);

        accessor.AddLink();
        accessor.SelectedFormat.Should().NotBeNull();
        definition.LinkFormats.Should().ContainSingle();

        accessor.RemoveLink();
        definition.LinkFormats.Should().BeEmpty();

        accessor.RemoveCategory();
        accessor.Categories.ItemCount.Should().Be(0);
        accessor.SelectedDefinition.Should().BeNull();
    }

    [AvaloniaTest]
    public async Task Revision_links_templates_should_prefer_upstream_and_run_as_owned_work()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        DistributedSettings settings = logic.DistributedSettingsSet.LocalSettings;
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, repository.Module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();
        repository.Module.AddRemote("origin", "https://github.com/origin/project.git").Should().BeEmpty();
        repository.Module.AddRemote("fork", "https://github.com/fork/project.git").Should().BeEmpty();
        repository.Module.AddRemote("upstream", "https://github.com/upstream/project.git").Should().BeEmpty();

        MenuItem gitHub = accessor.TemplateItems.Single(item => item.Tag is GitHubExternalLinkDefinitionExtractor);
        gitHub.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await accessor.JoinTemplateOperationsAsync().WaitAsync(TimeSpan.FromSeconds(10));
        page.SaveSettings();

        IReadOnlyList<ExternalLinkDefinition> definitions = new ExternalLinksManager(settings)
            .GetEffectiveSettings();
        definitions.Should().HaveCount(3);
        definitions.SelectMany(definition => definition.LinkFormats)
            .Select(format => format.Format ?? string.Empty)
            .Should().OnlyContain(format =>
                format.Contains("github.com/upstream/project", StringComparison.Ordinal));
        accessor.Categories.ItemCount.Should().Be(3);
    }

    [AvaloniaTest]
    public async Task Revision_links_templates_should_leave_the_new_settings_scope_selected()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        IGitModule module = Substitute.For<IGitModule>();
        TaskCompletionSource<IReadOnlyList<Remote>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.GetRemotesAsync().Returns(pending.Task);
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();
        MenuItem gitHub = accessor.TemplateItems.Single(item => item.Tag is GitHubExternalLinkDefinitionExtractor);
        IconSplitButton add = page.FindControl<IconSplitButton>("Add")!;

        gitHub.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        try
        {
            add.IsEnabled.Should().BeFalse();
            page.SetDistributedSettings();
            add.IsEnabled.Should().BeTrue();
            accessor.AddCategory();
        }
        finally
        {
            const string url = "https://github.com/upstream/project.git";
            pending.TrySetResult([new Remote("upstream", url, url)]);
        }

        ExternalLinkDefinition? draft = accessor.SelectedDefinition;
        draft.Should().NotBeNull();
        await accessor.JoinTemplateOperationsAsync().WaitAsync(TimeSpan.FromSeconds(10));
        accessor.Categories.Items.Should().ContainSingle().Which.Should().BeSameAs(draft);
        accessor.SelectedDefinition.Should().BeSameAs(draft);
        add.IsEnabled.Should().BeTrue();
    }

    [AvaloniaTest]
    public void Revision_links_should_keep_the_category_frame_when_the_scope_is_disabled()
    {
        using RevisionLinksSettingsPage page = new();
        ListBox categories = page.FindControl<ListBox>("_NO_TRANSLATE_Categories")!;
        Window window = new() { Content = page.GuiControl, Width = 900, Height = 640 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            categories.IsEnabled = false;
            Border frame = categories.GetVisualDescendants().OfType<Border>()
                .Single(part => part.Name == "border");

            frame.BorderThickness.Should().Be(new Thickness(1));
            frame.Background.Should().NotBeNull();
            frame.BorderBrush.Should().NotBeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Revision_links_settings_should_keep_edits_on_the_category_that_owned_the_fields()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        DistributedSettings settings = logic.DistributedSettingsSet.LocalSettings;
        new ExternalLinksStorage().Save(settings,
        [
            new ExternalLinkDefinition { Name = "First", SearchPattern = "first" },
            new ExternalLinkDefinition { Name = "Second", SearchPattern = "second" },
        ]);
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, repository.Module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();
        Window window = new() { Content = page.GuiControl, Width = 900, Height = 620 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            accessor.SelectedDefinition.Should().NotBeNull();
            ExternalLinkDefinition first = accessor.SelectedDefinition!;
            accessor.Name.Focus().Should().BeTrue();
            accessor.Name.Text = "Renamed";
            accessor.SearchPattern.Text = "  issue-(\\d+)  ";
            accessor.NestedPattern.Text = "  capture  ";
            accessor.RemotePattern.Text = "  github  ";
            accessor.UseRemotes.Text = "  upstream  ";

            accessor.Categories.SelectedIndex = 1;

            accessor.SelectedDefinition!.Name.Should().Be("Second");
            accessor.SearchPattern.Text.Should().Be("second");
            accessor.Categories.ContainerFromItem(first).Should().BeOfType<ListBoxItem>().Subject
                .Presenter!.Child.Should().BeOfType<TextBlock>().Subject.Text.Should().Be("Renamed");
            page.SaveSettings();

            ExternalLinkDefinition saved = new ExternalLinksStorage().Load(settings)!.Single(definition => definition.Name == "Renamed");
            saved.SearchPattern.Should().Be("issue-(\\d+)");
            saved.NestedSearchPattern.Should().Be("capture");
            saved.RemoteSearchPattern.Should().Be("github");
            saved.UseRemotesPattern.Should().Be("upstream");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task Revision_links_templates_should_keep_pending_edits_and_select_the_installed_definition()
    {
        using AppSettingsTestScope settingsScope = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        using CommonLogic logic = new(repository.Module);
        IGitModule module = Substitute.For<IGitModule>();
        TaskCompletionSource<IReadOnlyList<Remote>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        module.GetRemotesAsync().Returns(pending.Task);
        using RevisionLinksSettingsPage page = CreateEditableRevisionLinksPage(logic, module);
        RevisionLinksSettingsTestSupport.Accessor accessor = page.GetTestAccessor();
        accessor.AddCategory();
        MenuItem gitHub = accessor.TemplateItems.Single(item => item.Tag is GitHubExternalLinkDefinitionExtractor);
        gitHub.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        accessor.Name.Text = "My issues";
        accessor.SearchPattern.Text = "  ticket  ";

        const string url = "https://github.com/upstream/project.git";
        pending.SetResult([new Remote("upstream", url, url)]);
        await accessor.JoinTemplateOperationsAsync().WaitAsync(TimeSpan.FromSeconds(10));
        accessor.SelectedDefinition.Should().NotBeNull();
        ExternalLinkDefinition installed = accessor.SelectedDefinition!;
        installed.Name.Should().NotBe("My issues");
        accessor.Categories.Items.OfType<ExternalLinkDefinition>().Single(definition => definition.Name == "My issues")
            .SearchPattern.Should().Be("ticket");

        gitHub.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await accessor.JoinTemplateOperationsAsync().WaitAsync(TimeSpan.FromSeconds(10));

        accessor.SelectedDefinition.Should().BeSameAs(installed);
        accessor.Categories.ItemCount.Should().Be(4);
    }

    [AvaloniaTest]
    public void Revision_links_settings_should_preserve_original_translation_identities()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        RevisionLinksSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "$this", "Text", "Revision links");
        translation.Received(1).AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "CaptionCol", "HeaderText", "Caption");
        translation.Received(1).AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "URICol", "HeaderText", "URI");
        translation.Received(1).AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "_addTemplate", "Text", "Add {0} templates");
        translation.DidNotReceive().AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "CaptionCol", "Text", Arg.Any<string>());
        translation.DidNotReceive().AddTranslationItem(
            nameof(RevisionLinksSettingsPage), "URICol", "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    public void FormSettings_should_register_and_navigate_to_the_scripts_page()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        ScriptsSettingsPage scripts = accessor.SettingsTreeView.SettingsPages
            .OfType<ScriptsSettingsPage>()
            .Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Select(node => node.Tag)
            .Should().Contain(scripts);

        form.GotoPage(ScriptsSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(scripts);
        scripts.GetTitle().Should().Be("Scripts");
    }

    [AvaloniaTest]
    public void Scripts_settings_should_clear_invalid_embedded_icons_on_unselected_rows()
    {
        System.ComponentModel.BindingList<ScriptInfo> scripts =
        [
            new() { Name = "Valid", Icon = "Push" },
            new() { Name = "Wrong case", Icon = "push", IconFilePath = "custom.png" },
            new() { Name = "Missing", Icon = "UnknownScriptIcon" },
        ];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<serialized-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        string? originalOwnScripts = AppSettings.OwnScripts;
        try
        {
            ScriptsSettingsPage page = new(services);
            page.LoadSettings();
            page.SaveSettings();

            scripts.Select(script => script.Icon).Should().Equal("Push", null, null);
            scripts[1].IconFilePath.Should().Be("custom.png");
        }
        finally
        {
            AppSettings.OwnScripts.Value = originalOwnScripts;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false)]
    [TestCase(true)]
    public void Scripts_settings_should_preview_the_file_association_and_preserve_the_icon_path(bool associationAvailable)
    {
        using AppSettingsTestScope settings = new();
        DirectoryInfo directory = Directory.CreateTempSubdirectory("ge-script-association-");
        string path = Path.Combine(directory.FullName, "fixture.data");
        File.WriteAllText(path, "This file can supply an associated icon, but is not an image.");
        System.ComponentModel.BindingList<ScriptInfo> scripts = [new() { Name = "Custom icon", Icon = "Push" }];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<serialized-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
        WinFormsShims.IIconExtractor extractor = Substitute.For<WinFormsShims.IIconExtractor>();
        IImage associated = GitUI.Properties.Images.StatusBadgeSuccess;
        extractor.Extract(path).Returns(associationAvailable ? new WinFormsShims.Icon { PlatformIcon = associated } : null);
        ScriptsSettingsPage page = new(services);
        Window owner = new() { Content = page, Width = 850, Height = 560 };
        try
        {
            WinFormsShims.ShimHost.IconExtractor = extractor;
            page.LoadSettings();
            owner.Show();
            Dispatcher.UIThread.RunJobs();
            ListBox list = page.FindControl<ListBox>("lvScripts")!;
            Grid initialRow = ((ListBoxItem)list.Items[0]!).Content.Should().BeOfType<Grid>().Which;
            initialRow.Children.OfType<Image>().Single().Source.Should().BeSameAs(GitUI.Properties.Images.Push);
            page.FindControl<TextBox>("txtIconFilePath")!.Text = path;
            Dispatcher.UIThread.RunJobs();
            Grid row = ((ListBoxItem)list.Items[0]!).Content.Should().BeOfType<Grid>().Which;
            row.Children.OfType<Image>().Single().Source.Should()
                .BeSameAs(associationAvailable ? associated : GitUI.Properties.Images.Push);
            extractor.Received().Extract(path);

            page.SaveSettings();
            scripts.Single().IconFilePath.Should().Be(path);
            scripts.Single().Icon.Should().Be("Push");
        }
        finally
        {
            owner.Close();
            WinFormsShims.ShimHost.IconExtractor = previous;
            TestDirectory.Delete(directory.FullName);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(false, "same script")]
    [TestCase(false, "blocked selection")]
    [TestCase(false, "blocked edit")]
    [TestCase(false, "page detached")]
    [TestCase(true, "same script")]
    [TestCase(true, "blocked selection")]
    [TestCase(true, "blocked edit")]
    [TestCase(true, "page detached")]
    public async Task Scripts_settings_picker_should_block_input_and_cancel_when_detached(bool icon, string change)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope threading = new();
        string originalPath = Path.Combine(Path.GetTempPath(), "original script path.txt");
        string otherPath = Path.Combine(Path.GetTempPath(), "another script path.txt");
        string pickedPath = Path.Combine(Path.GetTempPath(), "picked script path.txt");
        string editedPath = Path.Combine(Path.GetTempPath(), "typed script path.txt");
        System.ComponentModel.BindingList<ScriptInfo> scripts =
        [
            new() { Name = "First script", Command = originalPath, IconFilePath = originalPath },
            new() { Name = "Second script", Command = otherPath, IconFilePath = otherPath },
        ];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<serialized-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);

        TaskCompletionSource pickerOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<IStorageFile>> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IStorageProvider provider = Substitute.For<IStorageProvider>();
        provider.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(_ => pickerOpened.SetResult()))
            .Returns(selection.Task);
        IStorageFile file = Substitute.For<IStorageFile>();
        Uri pickedUri = new(pickedPath);
        file.Path.Returns(pickedUri);
        provider.TryGetFileFromPathAsync(pickedUri).Returns(file);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(provider);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        ScriptsSettingsPage page = new(services);
        Window window = new() { Content = page, Width = 820, Height = 550 };
        try
        {
            window.Show();
            page.LoadSettings();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBox list = page.FindControl<ListBox>("lvScripts")!;
            TextBox pathEditor = page.FindControl<TextBox>(icon ? "txtIconFilePath" : "txtCommand")!;
            Button browse = page.FindControl<Button>(icon ? "btnBrowseIcon" : "btnBrowseCommand")!;
            list.SelectedIndex.Should().Be(0);
            pathEditor.Text.Should().Be(originalPath);

            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await pickerOpened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (change == "blocked selection")
            {
                window.ClickControl((ListBoxItem)list.Items[1]!);
                list.SelectedIndex.Should().Be(0);
            }
            else if (change == "blocked edit")
            {
                window.TypeText(pathEditor, editedPath);
                pathEditor.Text.Should().Be(originalPath);
            }
            else if (change == "page detached")
            {
                window.Content = null;
            }

            selection.SetResult([file]);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            Dispatcher.UIThread.RunJobs();
            page.SaveSettings();

            string expectedFirstPath = change == "page detached" ? originalPath : pickedPath;
            (icon ? scripts[0].IconFilePath : scripts[0].Command).Should().Be(expectedFirstPath);
            (icon ? scripts[1].IconFilePath : scripts[1].Command).Should().Be(otherPath);
        }
        finally
        {
            selection.TrySetResult([]);
            window.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(true, "unchanged")]
    [TestCase(true, "blocked edit")]
    [TestCase(true, "detached")]
    [TestCase(false, "unchanged")]
    [TestCase(false, "blocked edit")]
    [TestCase(false, "detached")]
    [TestCase(false, "blocked SSH mode")]
    public async Task Executable_settings_picker_should_block_input_and_cancel_when_detached(bool git, string change)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope threading = new();
        string pickerDirectory = Path.Combine(Path.GetTempPath(), $"settings-picker-{Guid.NewGuid():N}");
        string originalPath = Path.Combine(pickerDirectory, "original");
        string pickedPath = Path.Combine(pickerDirectory, "picked");
        string editedPath = Path.Combine(pickerDirectory, "edited");
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<IStorageFile>> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IServiceProvider services = Substitute.For<IServiceProvider>();
        IStorageProvider provider = Substitute.For<IStorageProvider>();
        provider.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(_ => opened.SetResult())).Returns(selection.Task);
        IStorageFile file = Substitute.For<IStorageFile>();
        Uri pickedUri = new(pickedPath);
        file.Path.Returns(pickedUri);
        provider.TryGetFileFromPathAsync(pickedUri).Returns(file);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(provider);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        SettingsPageWithHeader page = git ? new GitSettingsPage(services) : new SshSettingsPage(services);
        Window owner = new() { Content = page, Width = 820, Height = 550 };
        try
        {
            owner.Show();
            if (!git)
            {
                page.FindControl<RadioButton>("Other")!.IsChecked = true;
            }

            TextBox target = page.FindControl<TextBox>(git ? "GitPath" : "OtherSsh")!;
            Button browse = page.FindControl<Button>(git ? "BrowseGitPath" : "OtherSshBrowse")!;
            target.Text = originalPath;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            browse.IsEffectivelyEnabled.Should().BeTrue();
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            switch (change)
            {
                case "blocked edit":
                    owner.TypeText(target, editedPath);
                    target.Text.Should().Be(originalPath);
                    break;
                case "detached":
                    owner.Content = null;
                    break;
                case "blocked SSH mode":
                    owner.ClickControl(page.FindControl<RadioButton>("OpenSSH")!);
                    page.FindControl<RadioButton>("Other")!.IsChecked.Should().BeTrue();
                    break;
            }

            selection.SetResult([file]);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            Dispatcher.UIThread.RunJobs();
            string expected = change == "detached" ? originalPath : pickedPath;
            target.Text.Should().Be(expected);
            if (git)
            {
                string[] executableNames = OperatingSystem.IsWindows() ? ["git.exe", "git.cmd"] : ["git"];
                await provider.Received(1).OpenFilePickerAsync(Arg.Is<FilePickerOpenOptions>(options =>
                    options.FileTypeFilter != null && options.FileTypeFilter.Count == 2
                    && options.FileTypeFilter[0].Patterns!.SequenceEqual(executableNames)
                    && options.FileTypeFilter[1] == FilePickerFileTypes.All));
            }
        }
        finally
        {
            selection.TrySetResult([]);
            owner.Close();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    [TestCase(null, "unchanged")]
    [TestCase(null, "edited")]
    [TestCase(null, "cancel")]
    [TestCase(null, "scope")]
    [TestCase(DiffMergeToolType.Diff, "unchanged")]
    [TestCase(DiffMergeToolType.Diff, "edited")]
    [TestCase(DiffMergeToolType.Diff, "tool")]
    [TestCase(DiffMergeToolType.Diff, "command")]
    [TestCase(DiffMergeToolType.Diff, "scope")]
    [TestCase(DiffMergeToolType.Merge, "unchanged")]
    [TestCase(DiffMergeToolType.Merge, "command")]
    [TestCase(DiffMergeToolType.Merge, "scope")]
    public async Task Git_config_picker_should_keep_the_current_scope_and_fields(DiffMergeToolType? toolType, string change)
    {
        using AppSettingsTestScope settings = new();
        using JoinableTaskContextTestScope threading = new();
        using GitModuleTestHelper repository = new(nameof(SettingsDialogTests));
        string directory = repository.Module.WorkingDir;
        string originalPath = Path.Combine(directory, "original.txt");
        string pickedPath = Path.Combine(directory, "picked.txt");
        string editedPath = Path.Combine(directory, "edited.txt");
        repository.Module.SetSetting("commit.template", originalPath);
        string toolSetting = toolType == DiffMergeToolType.Merge ? "merge" : "diff";
        repository.Module.SetSetting($"{toolSetting}.tool", "kdiff3");
        repository.Module.SetSetting($"{toolSetting}tool.kdiff3.path", originalPath);
        using CommonLogic logic = new(repository.Module);
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<IStorageFile>> selection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IServiceProvider services = Substitute.For<IServiceProvider>();
        GitUICommands commands = new(services, repository.Module);
        IStorageProvider provider = Substitute.For<IStorageProvider>();
        provider.OpenFilePickerAsync(Arg.Do<FilePickerOpenOptions>(_ => opened.SetResult())).Returns(selection.Task);
        IStorageFile file = Substitute.For<IStorageFile>();
        Uri pickedUri = new(pickedPath);
        file.Path.Returns(pickedUri);
        provider.TryGetFileFromPathAsync(pickedUri).Returns(file);
        IStorageProviderFactory factory = Substitute.For<IStorageProviderFactory>();
        factory.CreateProvider(Arg.Any<TopLevel>()).Returns(provider);
        using IDisposable locator = FileRevealTests.InstallStorageFactory(factory);

        using GitConfigSettingsPage page = SettingsPageBase.Create<GitConfigSettingsPage>(host, commands);
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        Window owner = new() { Content = header, Width = 900, Height = 640 };
        try
        {
            owner.Show();
            header.FindControl<RadioButton>("LocalRB")!.IsChecked = true;
            page.OnPageShown();
            string toolField = toolType == DiffMergeToolType.Merge ? "MergeTool" : "DiffTool";
            TextBox target = page.FindControl<TextBox>(toolType is null ? "txtCommitTemplatePath" : $"txt{toolField}Path")!;
            TextBox command = page.FindControl<TextBox>($"txt{toolField}Command")!;
            ComboBox toolSelector = page.FindControl<ComboBox>($"_NO_TRANSLATE_cbo{toolField}")!;
            Button browse = page.FindControl<Button>(toolType is null ? "btnCommitTemplateBrowse" : $"btn{toolField}Browse")!;
            if (toolType is not null)
            {
                toolSelector.Text = "kdiff3";
                target.Text = originalPath;
                command.Text = "previous tool command";
            }

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            page.ReadOnly.Should().BeFalse();
            browse.IsEffectivelyEnabled.Should().BeTrue();
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            switch (change)
            {
                case "edited":
                case "cancel":
                    target.Text = editedPath;
                    break;
                case "scope":
                    header.FindControl<RadioButton>("EffectiveRB")!.IsChecked = true;
                    page.ReadOnly.Should().BeTrue();
                    break;
                case "tool":
                    toolSelector.Text = "meld";
                    break;
                case "command":
                    command.Text = "typed newer tool command";
                    break;
            }

            Dispatcher.UIThread.RunJobs();
            string acceptedPath = toolType is null ? pickedPath : pickedPath.Replace('\\', '/');
            string? expected = change == "unchanged" ? acceptedPath : target.Text;
            string? expectedCommand = command.Text;
            selection.SetResult(change == "cancel" ? [] : [file]);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
            await ThreadHelper.JoinPendingOperationsAsync(deadline.Token);
            Dispatcher.UIThread.RunJobs();
            target.Text.Should().Be(expected);
            if (change == "command")
            {
                command.Text.Should().Be(expectedCommand);
            }
        }
        finally
        {
            selection.TrySetResult([]);
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Scripts_property_arguments_should_resize_to_fit_their_content()
    {
        using ScriptsSettingsPage page = new();
        TextBox arguments = page.FindControl<TextBox>("txtArguments")!;
        Window window = new() { Content = page.GuiControl, Width = 900, Height = 710 };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            arguments.Text = "first-argument";
            window.UpdateLayout();
            double singleLineHeight = arguments.Bounds.Height;

            arguments.Text = "first-argument\nsecond-argument\nthird-argument";
            window.UpdateLayout();

            singleLineHeight.Should().BeLessThan(arguments.MaxHeight);
            arguments.Bounds.Height.Should().BeGreaterThan(singleLineHeight);
            arguments.Bounds.Height.Should().BeLessThanOrEqualTo(arguments.MaxHeight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Scripts_settings_should_fit_the_last_list_column_to_the_command_text()
    {
        System.ComponentModel.BindingList<ScriptInfo> scripts =
        [
            new() { Name = "Short", Command = "git", Arguments = "status" },
            new() { Name = "Long", Command = "git", Arguments = new string('W', 80) },
        ];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        ScriptsSettingsPage page = new(services);
        Window window = new() { Content = page, Width = 820, Height = 550 };
        window.Show();
        try
        {
            page.LoadSettings();
            window.UpdateLayout();
            ListBox list = page.FindControl<ListBox>("lvScripts")!;
            Grid row = list.Items.OfType<ListBoxItem>().Last().Content.Should().BeOfType<Grid>().Subject;
            TextBlock command = row.Children.OfType<TextBlock>().Single(text => text.Text == $"git {scripts[1].Arguments}");
            command.Measure(Avalonia.Size.Infinity);
            double width = command.DesiredSize.Width - command.Margin.Left - command.Margin.Right;
            command.Bounds.Width.Should().BeGreaterThanOrEqualTo(width - 1);
            list.Scroll!.Extent.Width.Should().BeGreaterThan(list.Scroll.Viewport.Width);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Scripts_settings_should_focus_the_list_or_add_button_and_keep_details_columns_aligned([Values] bool empty)
    {
        System.ComponentModel.BindingList<ScriptInfo> scripts = [];
        if (!empty)
        {
            scripts.Add(new ScriptInfo { Name = "Commit check", Command = "git", Arguments = "status" });
        }

        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        ScriptsSettingsPage page = new(services);
        Window window = new() { Content = page, Width = 820, Height = 550 };
        try
        {
            window.Show();
            page.LoadSettings();
            page.OnPageShown();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            StackPanel actions = page.FindControl<StackPanel>("panelButtons")!;
            foreach ((int index, Button action) in actions.Children.OfType<Button>().Index())
            {
                action.Bounds.Size.Should().Be(new Size(26, 26));
                action.TranslatePoint(default, (Grid)actions.Parent!)!.Value.Should().Be(new Point(actions.Bounds.X, 3 + (index * 32)));
                action.GetVisualDescendants().OfType<Border>().Should().ContainSingle(border => border.Name == "PART_NativeButtonChrome");
            }

            if (empty)
            {
                page.FindControl<Button>("btnAdd")!.IsFocused.Should().BeTrue();
                return;
            }

            ListBox list = page.FindControl<ListBox>("lvScripts")!;
            list.IsKeyboardFocusWithin.Should().BeTrue();
            list.SelectedIndex.Should().Be(0);
            ListBoxItem first = (ListBoxItem)list.SelectedItem!;
            Grid row = (Grid)first.Content!;
            Grid header = (Grid)page.FindControl<TextBlock>("chdrNames")!.Parent!;
            foreach (Grid columns in new[] { header, row })
            {
                columns.ColumnDefinitions.Take(3).Sum(column => column.ActualWidth).Should().Be(200,
                    $"the {(columns == header ? "header" : "row")} has columns {string.Join(", ", columns.ColumnDefinitions.Select(column => column.ActualWidth))}");
                columns.ColumnDefinitions[3].ActualWidth.Should().Be(130);
            }

            Grid.GetColumnSpan(page.FindControl<TextBlock>("chdrNames")!).Should().Be(3);
            first.Bounds.Height.Should().Be(19);
            TextBox name = page.FindControl<TextBox>("txtName")!;
            name.Focus().Should().BeTrue();
            name.Text = "New check";
            Dispatcher.UIThread.RunJobs();
            name.IsFocused.Should().BeTrue("editing a displayed property must not send the next keystroke to the list");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Scripts_settings_should_keep_rows_when_only_execution_behavior_changes()
    {
        System.ComponentModel.BindingList<ScriptInfo> scripts =
        [
            new() { Name = "Commit check", Command = "git", Arguments = "status" },
            new() { Name = "Push check", Command = "git", Arguments = "log" },
            new() { Name = "Update notes", Command = "git", Arguments = "notes list" },
        ];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<serialized-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        ScriptsSettingsPage page = new(services);
        string? originalOwnScripts = AppSettings.OwnScripts;
        Window window = new() { Content = page, Width = 820, Height = 550 };
        try
        {
            window.Show();
            page.LoadSettings();
            ListBox list = page.FindControl<ListBox>("lvScripts")!;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ListBoxItem secondRow = (ListBoxItem)list.Items[1]!;
            CheckBox enabledGlyph = ((Grid)secondRow.Content!).Children.OfType<CheckBox>().Single();
            Point glyphPoint = enabledGlyph.TranslatePoint(new Point(enabledGlyph.Bounds.Width / 2, enabledGlyph.Bounds.Height / 2), window)!.Value;
            window.MouseDown(glyphPoint, MouseButton.Left);
            window.MouseUp(glyphPoint, MouseButton.Left);
            list.SelectedItem.Should().BeSameAs(secondRow);
            enabledGlyph.IsChecked.Should().BeTrue();
            page.FindControl<CheckBox>("chkEnabled")!.IsChecked.Should().BeTrue();

            Grid propertyLayout = (Grid)page.FindControl<TextBox>("txtName")!.Parent!;
            propertyLayout.ColumnDefinitions[0].ActualWidth.Should().Be(240);

            ListBoxItem[] initialRows = [.. list.Items.OfType<ListBoxItem>()];
            ListBoxItem selectedRow = (ListBoxItem)list.SelectedItem!;
            List<ListBoxItem> observedRows = [.. initialRows];
            foreach (string name in new[] { "chkAskConfirmation", "chkRunInBackground", "chkIsPowerShell", "chkAddToRevisionGridContextMenu" })
            {
                page.FindControl<CheckBox>(name)!.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                observedRows.AddRange(list.Items.OfType<ListBoxItem>());
            }

            observedRows.Distinct(ReferenceEqualityComparer.Instance).Should().HaveCount(initialRows.Length,
                "editing behavior absent from the scripts list should retain its existing rows");
            list.SelectedItem.Should().BeSameAs(selectedRow);
            page.SaveSettings();

            scripts[0].AskConfirmation.Should().BeFalse();
            scripts[1].AskConfirmation.Should().BeTrue();
            scripts[1].RunInBackground.Should().BeTrue();
            scripts[1].IsPowerShell.Should().BeTrue();
            scripts[1].AddToRevisionGridContextMenu.Should().BeTrue();
            scripts[2].RunInBackground.Should().BeFalse();

            page.FindControl<CheckBox>("chkEnabled")!.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Grid row = ((ListBoxItem)list.SelectedItem!).Content.Should().BeOfType<Grid>().Subject;
            row.Children.OfType<CheckBox>().Single().IsChecked.Should().BeFalse(
                "editing Enabled must still update the list because each row displays it");
        }
        finally
        {
            window.Close();
            AppSettings.OwnScripts.Value = originalOwnScripts;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Script_icon_input_should_replace_both_sources_and_reopen_the_escaped_script_name()
    {
        using AppSettingsTestScope settings = new();
        using GitModuleTestHelper repository = new("script icon");
        string iconPath = Path.Combine(repository.TemporaryPath, "custom icon.png");
        using (RenderTargetBitmap icon = new(new PixelSize(9, 11)))
        {
            icon.Save(iconPath, PngBitmapEncoderOptions.Default);
        }

        ScriptsManager manager = new();
        manager.GetScripts().Clear();
        ScriptInfo script = new() { Name = "Initial", Icon = "EditFile", Command = "git", Arguments = "version" };
        manager.GetScripts().Add(script);
        IImage original = script.GetIcon()!;
        string? selectedName = null;
        await EditAsync(manager, (window, page) =>
        {
            TextBox name = page.FindControl<TextBox>("txtName")!;
            Enter(window, name, "&Build && Test");
            ComboBox picker = page.FindControl<ComboBox>("cbxIcon")!;
            object embedded = picker.Items[picker.SelectedIndex + 1]!;
            selectedName = (((string? Name, IImage? Image))embedded).Name;
            selectedName.Should().NotBeNullOrEmpty().And.NotBe("EditFile");
            picker.BringIntoView();
            picker.Focus().Should().BeTrue();
            window.PressKey(Key.Down, PhysicalKey.ArrowDown);
            picker.SelectedItem.Should().Be(embedded);
            ListBox rowList = page.FindControl<ListBox>("lvScripts")!;
            IImage? namedIcon = GetPreview();
            namedIcon.Should().NotBeSameAs(original).And.NotBeNull();
            TextBox iconFile = page.FindControl<TextBox>("txtIconFilePath")!;
            if (OperatingSystem.IsWindows())
            {
                string associatedFile = Path.Combine(repository.TemporaryPath, "associated.txt");
                File.WriteAllText(associatedFile, "local association fixture");
                WinFormsShims.IIconExtractor? previous = WinFormsShims.ShimHost.IconExtractor;
                WinFormsShims.ShimHost.IconExtractor = new AssociatedFileIconExtractor();
                try
                {
                    Enter(window, iconFile, associatedFile);
                    GetPreview().Should().NotBeSameAs(namedIcon).And.BeAssignableTo<Bitmap>()
                        .Which.PixelSize.Should().Be(new PixelSize(16, 16));
                }
                finally
                {
                    WinFormsShims.ShimHost.IconExtractor = previous;
                }
            }

            Enter(window, iconFile, iconPath);
            GetPreview()!.Size.Should().Be(new Size(9, 11));
            return Task.CompletedTask;

            IImage? GetPreview()
            {
                using IDisposable? current = window.CaptureRenderedFrame();
                return rowList.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Image>().Single().Source;
            }
        });

        new ScriptsManager().GetScripts().Should().ContainSingle().Which.GetIcon()!.Size.Should().Be(new Size(9, 11));
        ScriptsManager reopened = new();
        ScriptInfo persisted = reopened.GetScripts().Single();
        persisted.Icon.Should().Be(selectedName);
        persisted.IconFilePath.Should().Be(iconPath);
        persisted.GetDisplayName().Should().Be("Build & Test");
        await EditAsync(reopened, (window, page) =>
        {
            TextBox path = page.FindControl<TextBox>("txtIconFilePath")!;
            path.Text.Should().Be(iconPath);
            window.ClickControl(path);
            window.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            window.PressKey(Key.Back, PhysicalKey.Backspace);
            return Task.CompletedTask;
        });
        ScriptInfo restored = new ScriptsManager().GetScripts().Single();
        restored.IconFilePath.Should().BeNullOrEmpty();
        restored.GetIcon()!.Size.Should().NotBe(new Size(9, 11));

        static void Enter(Window window, TextBox input, string text)
        {
            window.ClickControl(input);
            window.PressKey(Key.A, PhysicalKey.A, RawInputModifiers.Control);
            window.KeyTextInput(text);
        }

        static async Task EditAsync(ScriptsManager scripts, Func<Window, ScriptsSettingsPage, Task> change)
        {
            IServiceProvider services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IScriptsManager)).Returns(scripts);
            ScriptsSettingsPage page = new(services);
            page.LoadSettings();
            Button save = new() { Content = "OK" };
            DockPanel layout = new();
            DockPanel.SetDock(save, Dock.Bottom);
            layout.Children.Add(save);
            layout.Children.Add(page);
            using InitializedTestForm window = new() { Width = 1000, Height = 830, Content = layout, AcceptButton = save };
            save.Click += (_, _) =>
            {
                page.SaveSettings();
                window.Close();
            };
            window.Show();
            try
            {
                using IDisposable? frame = window.CaptureRenderedFrame();
                await change(window, page);
                window.ClickControl(save);
                window.IsVisible.Should().BeFalse();
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Scripts_settings_should_roundtrip_every_serialized_field()
    {
        ScriptInfo original = new()
        {
            Enabled = false,
            HotkeyCommandIdentifier = 9017,
            Name = "Original",
            Command = "git",
            Arguments = "status",
            AskConfirmation = false,
            IsPowerShell = false,
            OnEvent = ScriptEvent.BeforeCommit,
            AddToRevisionGridContextMenu = false,
            RunInBackground = false,
            Icon = "Pull",
            IconFilePath = "old-icon.png",
        };
        System.ComponentModel.BindingList<ScriptInfo> scripts = [original];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<serialized-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        string? originalOwnScripts = AppSettings.OwnScripts;

        try
        {
            ScriptsSettingsPage page = new(services);
            page.LoadSettings();
            ComboBox onEvent = page.FindControl<ComboBox>("cbxOnEvent")!;
            TextBox nameControl = page.FindControl<TextBox>("txtName")!;
            CheckBox enabled = page.FindControl<CheckBox>("chkEnabled")!;
            TextBox commandControl = page.FindControl<TextBox>("txtCommand")!;
            TextBox arguments = page.FindControl<TextBox>("txtArguments")!;
            ComboBox icon = page.FindControl<ComboBox>("cbxIcon")!;
            TextBox iconFilePath = page.FindControl<TextBox>("txtIconFilePath")!;
            CheckBox askConfirmation = page.FindControl<CheckBox>("chkAskConfirmation")!;
            CheckBox runInBackground = page.FindControl<CheckBox>("chkRunInBackground")!;
            CheckBox isPowerShell = page.FindControl<CheckBox>("chkIsPowerShell")!;
            CheckBox addToRevisionGridContextMenu = page.FindControl<CheckBox>("chkAddToRevisionGridContextMenu")!;
            onEvent.Items.Cast<ScriptEvent>().Should().Equal(Enum.GetValues<ScriptEvent>());

            nameControl.Text = "Updated";
            enabled.IsChecked = true;
            commandControl.Text = "pwsh";
            arguments.Text = "-File test.ps1";
            onEvent.SelectedItem = ScriptEvent.AfterPush;
            icon.SelectedItem = icon.Items.Single(item => icon.ItemTemplate!.Build(item) is StackPanel row
                && row.Children.OfType<TextBlock>().Any(label => label.Text == "Push"));
            iconFilePath.Text = "new-icon.png";
            askConfirmation.IsChecked = true;
            runInBackground.IsChecked = true;
            isPowerShell.IsChecked = true;
            addToRevisionGridContextMenu.IsChecked = true;

            page.SaveSettings();

            ScriptInfo saved = scripts.Should().ContainSingle().Subject;
            saved.Enabled.Should().BeTrue();
            saved.HotkeyCommandIdentifier.Should().Be(9017);
            saved.Name.Should().Be("Updated");
            saved.Command.Should().Be("pwsh");
            saved.Arguments.Should().Be("-File test.ps1");
            saved.AskConfirmation.Should().BeTrue();
            saved.IsPowerShell.Should().BeTrue();
            saved.OnEvent.Should().Be(ScriptEvent.AfterPush);
            saved.AddToRevisionGridContextMenu.Should().BeTrue();
            saved.RunInBackground.Should().BeTrue();
            saved.Icon.Should().Be("Push");
            saved.IconFilePath.Should().Be("new-icon.png");
            AppSettings.OwnScripts.Value.Should().Be("<serialized-scripts />");
        }
        finally
        {
            AppSettings.OwnScripts.Value = originalOwnScripts;
        }
    }

    [AvaloniaTest]
    public void Scripts_settings_should_preserve_order_and_allocate_stable_user_hotkey_ids()
    {
        System.ComponentModel.BindingList<ScriptInfo> scripts =
        [
            new ScriptInfo { Name = "First", HotkeyCommandIdentifier = 9001 },
            new ScriptInfo { Name = "Second", HotkeyCommandIdentifier = 9010 },
        ];
        IScriptsManager manager = Substitute.For<IScriptsManager>();
        manager.GetScripts().Returns(scripts);
        manager.SerializeIntoXml().Returns("<ordered-scripts />");
        IServiceProvider services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IScriptsManager)).Returns(manager);
        string? originalOwnScripts = AppSettings.OwnScripts;

        try
        {
            ScriptsSettingsPage page = new(services);
            page.LoadSettings();
            ListBox scriptList = page.FindControl<ListBox>("lvScripts")!;
            Button moveDown = page.FindControl<Button>("btnMoveDown")!;
            Button addControl = page.FindControl<Button>("btnAdd")!;
            Button deleteControl = page.FindControl<Button>("btnDelete")!;

            scriptList.SelectedIndex = 1;
            page.OnPageShown();
            scriptList.SelectedIndex.Should().Be(0);
            moveDown.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            addControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            page.SaveSettings();
            scripts.Select(script => script.Name).Should().Equal("Second", "First", "<New Script>");
            scripts[^1].HotkeyCommandIdentifier.Should().Be(9011);
            deleteControl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            page.SaveSettings();

            scripts.Select(script => script.Name).Should().Equal("Second", "First");
            scripts.Select(script => script.HotkeyCommandIdentifier).Should().Equal(9010, 9001);
        }
        finally
        {
            AppSettings.OwnScripts.Value = originalOwnScripts;
        }
    }

    [AvaloniaTest]
    [TestCase("btnBrowseCommand")]
    [TestCase("btnBrowseIcon")]
    public void Scripts_settings_should_keep_property_editor_buttons_out_of_the_translation_catalog(string buttonName)
    {
        ITranslation translation = Substitute.For<ITranslation>();
        ScriptsSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.DidNotReceive().AddTranslationItem(nameof(ScriptsSettingsPage), buttonName, "Text", Arg.Any<string>());
    }

    [AvaloniaTest]
    public void Script_arguments_help_should_reactivate_the_open_window()
    {
        ScriptsSettingsPage page = new();
        Window owner = new() { Content = page };
        owner.Show();
        try
        {
            Button help = page.FindControl<Button>("btnArgumentsHelp")!;
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Window first = owner.OwnedWindows.Single();
            first.IsVisible.Should().BeTrue();
            owner.Activate();
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            owner.OwnedWindows.Should().ContainSingle().Which.Should().BeSameAs(first);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTest]
    public void Script_arguments_help_should_keep_the_modeless_editor_open_until_close_or_detachment()
    {
        ScriptsSettingsPage page = new();
        Window owner = new() { Content = page, Width = 720, Height = 600 };
        owner.Show();
        try
        {
            Button help = page.FindControl<Button>("btnArgumentsHelp")!;
            help.Focus().Should().BeTrue();
            owner.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            owner.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            SimpleHelpDisplayDialog dialog = owner.OwnedWindows.Single().Should().BeOfType<SimpleHelpDisplayDialog>().Which;
            dialog.Owner.Should().BeSameAs(owner);
            dialog.Modal.Should().BeFalse();
            dialog.Title.Should().Be("Arguments help");
            TextBox editor = dialog.ContentTextBox;
            editor.IsFocused.Should().BeTrue();
            editor.SelectionStart.Should().Be(0);
            editor.SelectionEnd.Should().Be(0);
            editor.Text.Should().StartWith("Use {option} for normal replacement.").And.EndWith("{ColumnNumber}");
            editor.Text.Should().NotContain("\r\r\n");
            dialog.KeyPress(Key.Right, RawInputModifiers.Control, PhysicalKey.ArrowRight, keySymbol: null);
            dialog.KeyPress(Key.Right, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.ArrowRight, keySymbol: null);
            editor.SelectedText.Should().Be("{");
            dialog.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, keySymbol: null);
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
            dialog.IsVisible.Should().BeTrue();
            editor.Text.Should().Be(dialog.ContentText);

            dialog.Close();
            owner.OwnedWindows.Should().BeEmpty();
            help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Window replacement = owner.OwnedWindows.Single();
            replacement.Should().NotBeSameAs(dialog);
            owner.Content = null;
            Dispatcher.UIThread.RunJobs();
            replacement.IsVisible.Should().BeFalse();
            owner.OwnedWindows.Should().BeEmpty();
        }
        finally
        {
            owner.Close();
        }
    }

    [Test]
    public void Script_icon_key_should_prefer_an_existing_file_and_fall_back_when_removed()
    {
        Type proxy = typeof(ScriptsSettingsPage).GetNestedType("ScriptInfoProxy", System.Reflection.BindingFlags.NonPublic)!;
        object script = Activator.CreateInstance(proxy)!;
        string iconPath = Path.GetTempFileName();
        try
        {
            proxy.GetProperty("IconFilePath")!.SetValue(script, iconPath);
            proxy.GetProperty("Icon")!.SetValue(script, "Commit");
            Key().Should().Be(iconPath);
        }
        finally
        {
            File.Delete(iconPath);
        }

        Key().Should().Be("Commit");
        proxy.GetProperty("Icon")!.SetValue(script, null);
        Key().Should().BeEmpty();

        string Key() => (string)proxy.GetMethod("GetIconImageKey")!.Invoke(script, null)!;
    }

    [AvaloniaTest]
    public void Scripts_settings_should_preserve_original_translation_keys_and_help_content()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        ScriptsSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(ScriptsSettingsPage), "_scriptSettingsPageHelpDisplayArgumentsHelp", "Text", "Arguments help");
        translation.Received(1).AddTranslationItem(
            nameof(ScriptsSettingsPage), "_scriptSettingsPageHelpDisplayContent", "Text", Arg.Is<string>(text =>
                text.Contains("{SelectedRelativePaths}", StringComparison.Ordinal)
                && text.Contains("{ColumnNumber}", StringComparison.Ordinal)));
        page.FindControl<Button>("btnArgumentsHelp")!.Content.Should().Be("?");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_hotkeys_after_scripts()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        List<ISettingsPage> pages = accessor.SettingsTreeView.SettingsPages.ToList();
        ScriptsSettingsPage scripts = pages.OfType<ScriptsSettingsPage>().Single();
        HotkeysSettingsPage hotkeys = pages.OfType<HotkeysSettingsPage>().Single();

        pages.IndexOf(scripts).Should().BeLessThan(pages.IndexOf(hotkeys));

        form.GotoPage(HotkeysSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(hotkeys);
        hotkeys.GetTitle().Should().Be("Hotkeys");
    }

    [AvaloniaTest]
    public void Hotkeys_settings_should_capture_apply_clear_reset_and_save()
    {
        string? serializedHotkeys = AppSettings.SerializedHotkeys;
        AppSettings.SerializedHotkeys.Value = string.Empty;
        try
        {
            IHotkeySettingsManager manager = HotkeySettingsTestSupport.CreateManagerWithoutUserScripts();
            IServiceProvider services = Substitute.For<IServiceProvider>();
            services.GetService(typeof(IHotkeySettingsManager)).Returns(manager);
            HotkeysSettingsPage page = new(services);
            ControlHotkeys control = page.FindControl<ControlHotkeys>("controlHotkeys")!;
            ListBox settings = control.FindControl<ListBox>("cmbSettings")!;
            ListBox mappings = control.FindControl<ListBox>("listMappings")!;
            TextboxHotkey hotkey = control.FindControl<TextboxHotkey>("txtHotkey")!;
            Button apply = control.FindControl<Button>("bApply")!;
            Button clear = control.FindControl<Button>("bClear")!;
            Button reset = control.FindControl<Button>("bResetToDefaults")!;
            Window window = new()
            {
                Content = page,
                Width = 791,
                Height = 525,
            };
            window.Show();
            try
            {
                page.LoadSettings();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                settings.BorderThickness.Should().Be(new Thickness(1));
                Color initialForeground = hotkey.Foreground.Should().BeAssignableTo<ISolidColorBrush>().Which.Color;
                initialForeground.R.Should().BeGreaterThan(initialForeground.G);
                initialForeground.R.Should().BeGreaterThan(initialForeground.B);
                settings.Items.Cast<HotkeySettings>().Select(item => item.Name).Should().ContainInOrder(
                    GitUI.Editor.FileViewer.HotkeySettingsName,
                    FormResolveConflicts.HotkeySettingsName,
                    RevisionDiffControl.HotkeySettingsName,
                    FormStash.HotkeySettingsName);
                settings.ContainerFromIndex(0)!.Bounds.Height.Should().BeInRange(15, 16);

                int browseIndex = settings.Items.Cast<HotkeySettings>()
                    .Select((setting, index) => (setting, index))
                    .Single(item => item.setting.Name == FormBrowse.HotkeySettingsName)
                    .index;
                settings.SelectedIndex = browseIndex;
                // Refresh is not a default Browse mapping in the original; customize
                // the source Commit mapping to exercise capture/apply/clear/reset/save.
                int commitIndex = mappings.Items
                    .Cast<HotkeyCommand>()
                    .Select((command, index) => (command, index))
                    .Single(item => item.command.CommandCode == (int)FormBrowse.Command.Commit)
                    .index;
                mappings.SelectedIndex = commitIndex;
                hotkey.Focus();

                window.KeyPress(
                    Key.F6,
                    RawInputModifiers.Control,
                    PhysicalKey.F6,
                    keySymbol: null);
                hotkey.KeyData.Should()
                    .Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                settings.Items.Cast<HotkeySettings>().ElementAt(browseIndex).Commands![commitIndex].KeyData.Should()
                    .Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.F6);
                Dispatcher.UIThread.RunJobs();
                mappings.GetVisualDescendants()
                    .OfType<TextBlock>()
                    .Should()
                    .Contain(textBlock => textBlock.Text == "Ctrl+F6");

                TextBlock key = mappings.GetVisualDescendants().OfType<TextBlock>().First(textBlock => textBlock.Text == "Ctrl+F6");
                Grid mappingRow = (Grid)key.Parent!;
                Border keyHeader = (Border)control.FindControl<TextBlock>("columnKey")!.Parent!;
                double commandWidth = mappingRow.ColumnDefinitions[0].ActualWidth;
                double keyWidth = mappingRow.ColumnDefinitions[1].ActualWidth;
                double headerWidth = keyHeader.Bounds.Width;
                window.Width += 110;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                mappingRow.ColumnDefinitions[0].ActualWidth.Should().Be(commandWidth);
                mappingRow.ColumnDefinitions[1].ActualWidth.Should().BeApproximately(keyWidth + 110, 1);
                keyHeader.Bounds.Width.Should().BeApproximately(headerWidth + 110, 1);

                mappings.SelectedIndex = commitIndex;
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                settings.Items.Cast<HotkeySettings>().ElementAt(browseIndex).Commands![commitIndex].KeyData.Should()
                    .Be(WinFormsShims.Keys.None);

                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                HotkeyCommand resetCommit = settings.Items.Cast<HotkeySettings>()
                    .Single(setting => setting.Name == FormBrowse.HotkeySettingsName)
                    .Commands!
                    .Single(command => command.CommandCode == (int)FormBrowse.Command.Commit);
                resetCommit.KeyData.Should().Be(WinFormsShims.Keys.Control | WinFormsShims.Keys.Space);

                page.SaveSettings();
                manager.LoadHotkeys(FormBrowse.HotkeySettingsName)
                    .Should()
                    .ContainSingle(command =>
                        command.CommandCode == (int)FormBrowse.Command.Commit
                        && command.KeyData == (WinFormsShims.Keys.Control | WinFormsShims.Keys.Space));
                window.CaptureRenderedFrame().Should().NotBeNull();
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            AppSettings.SerializedHotkeys.Value = serializedHotkeys!;
        }
    }

    [AvaloniaTest]
    public void Hotkeys_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        HotkeysSettingsPage page = new();
        ControlHotkeys control = page.GetLogicalDescendants()
            .OfType<ControlHotkeys>()
            .Single();

        page.AddTranslationItems(translation);
        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(HotkeysSettingsPage), "$this", "Text", "Hotkeys");
        translation.Received(1).AddTranslationItem(
            nameof(ControlHotkeys), "lHotkeyableItems", "Text", "Hotkeyable Items");
        translation.Received(1).AddTranslationItem(
            nameof(ControlHotkeys), "columnCommand", "Text", "Command");
        translation.Received(1).AddTranslationItem(
            nameof(ControlHotkeys), "columnKey", "Text", "Key");
        translation.Received(1).AddTranslationItem(
            nameof(ControlHotkeys), "txtHotkey", "Text", "None");
        translation.Received(1).AddTranslationItem(
            nameof(ControlHotkeys), "bResetToDefaults", "Text", "Reset all Hotkeys to defaults");
    }

    [AvaloniaTest]
    public void FormSettings_should_register_advanced_after_hotkeys_with_confirmations_beneath_it()
    {
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        List<ISettingsPage> pages = accessor.SettingsTreeView.SettingsPages.ToList();
        HotkeysSettingsPage hotkeys = pages.OfType<HotkeysSettingsPage>().Single();
        AdvancedSettingsPage advanced = pages.OfType<AdvancedSettingsPage>().Single();
        ConfirmationsSettingsPage confirmations = pages.OfType<ConfirmationsSettingsPage>().Single();

        pages.IndexOf(hotkeys).Should().BeLessThan(pages.IndexOf(advanced));

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem advancedNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is AdvancedSettingsPage);
        advancedNode.Items
            .OfType<TreeViewItem>()
            .Select(node => node.Tag)
            .Should()
            .ContainSingle(item => ReferenceEquals(item, confirmations));

        form.GotoPage(ConfirmationsSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(confirmations);
        confirmations.GetTitle().Should().Be("Confirmations");
    }

    [AvaloniaTest]
    public void Advanced_settings_should_roundtrip_live_values()
    {
        bool originalAlwaysShowCheckout = AppSettings.AlwaysShowCheckoutBranchDlg;
        bool originalUseLocalChanges = AppSettings.UseDefaultCheckoutBranchAction;
        bool originalDontShowHelpImages = AppSettings.DontShowHelpImages;
        bool originalAlwaysShowAdvanced = AppSettings.AlwaysShowAdvOpt;
        bool originalCheckForUpdates = AppSettings.CheckForUpdates;
        bool originalCheckForReleaseCandidates = AppSettings.CheckForReleaseCandidates;
        bool originalConsoleEmulator = AppSettings.UseConsoleEmulatorForCommands.Value;
        bool originalAutoNormalise = AppSettings.AutoNormaliseBranchName.Value;
        string originalAutoNormaliseSymbol = AppSettings.AutoNormaliseSymbol;
        bool originalForcedPush = AppSettings.CommitAndPushForcedWhenAmend;
        try
        {
            AppSettings.AlwaysShowCheckoutBranchDlg.Value = true;
            AppSettings.UseDefaultCheckoutBranchAction.Value = false;
            AppSettings.DontShowHelpImages.Value = true;
            AppSettings.AlwaysShowAdvOpt.Value = false;
            AppSettings.CheckForUpdates.Value = true;
            AppSettings.CheckForReleaseCandidates.Value = false;
            AppSettings.UseConsoleEmulatorForCommands.Value = true;
            AppSettings.AutoNormaliseBranchName.Value = false;
            AppSettings.AutoNormaliseSymbol = "-";
            AppSettings.CommitAndPushForcedWhenAmend.Value = false;

            AdvancedSettingsPage page = new();
            page.LoadSettings();
            CheckBox alwaysShowCheckoutDialog = page.FindControl<CheckBox>("chkAlwaysShowCheckoutDlg")!;
            CheckBox useLocalChangesAction = page.FindControl<CheckBox>("chkUseLocalChangesAction")!;
            CheckBox dontShowHelpImages = page.FindControl<CheckBox>("chkDontSHowHelpImages")!;
            CheckBox alwaysShowAdvancedOptions = page.FindControl<CheckBox>("chkAlwaysShowAdvOpt")!;
            SettingsCheckBox autoNormaliseBranchName = page.FindControl<SettingsCheckBox>("chkAutoNormaliseBranchName")!;
            ComboBox autoNormaliseSymbol = page.FindControl<ComboBox>("cboAutoNormaliseSymbol")!;
            Control updatesGroup = page.FindControl<Control>("grpUpdates")!;
            SettingsCheckBox consoleEmulator = page.FindControl<SettingsCheckBox>("chkConsoleEmulator")!;
            CheckBox checkForUpdates = page.FindControl<CheckBox>("chkCheckForUpdates")!;
            SettingsCheckBox checkForReleaseCandidates = page.FindControl<SettingsCheckBox>("chkCheckForRCVersions")!;
            CheckBox commitAndPushForcedWhenAmend = page.FindControl<CheckBox>("chkCommitAndPushForcedWhenAmend")!;

            alwaysShowCheckoutDialog.IsChecked.Should().BeTrue();
            useLocalChangesAction.IsChecked.Should().BeFalse();
            dontShowHelpImages.IsChecked.Should().BeTrue();
            alwaysShowAdvancedOptions.IsChecked.Should().BeFalse();
            autoNormaliseBranchName.Checked.Should().BeFalse();
            autoNormaliseSymbol.IsEnabled.Should().BeFalse();
            autoNormaliseSymbol.SelectedItem!.ToString().Should().Be("-");
            updatesGroup.IsVisible.Should().BeTrue();
            consoleEmulator.IsVisible.Should().BeTrue();
            consoleEmulator.Checked.Should().BeTrue();
            checkForUpdates.IsVisible.Should().BeTrue();
            checkForReleaseCandidates.IsVisible.Should().BeTrue();

            alwaysShowCheckoutDialog.IsChecked = false;
            useLocalChangesAction.IsChecked = true;
            dontShowHelpImages.IsChecked = false;
            alwaysShowAdvancedOptions.IsChecked = true;
            autoNormaliseBranchName.Checked = true;
            autoNormaliseSymbol.IsEnabled.Should().BeTrue();
            autoNormaliseSymbol.SelectedItem = autoNormaliseSymbol.Items
                .Cast<object>()
                .Single(item => item.ToString() == "(none)");
            consoleEmulator.Checked = false;
            commitAndPushForcedWhenAmend.IsChecked = true;
            page.SaveSettings();

            AppSettings.AlwaysShowCheckoutBranchDlg.Value.Should().BeFalse();
            AppSettings.UseDefaultCheckoutBranchAction.Value.Should().BeTrue();
            AppSettings.DontShowHelpImages.Value.Should().BeFalse();
            AppSettings.AlwaysShowAdvOpt.Value.Should().BeTrue();
            AppSettings.AutoNormaliseBranchName.Value.Should().BeTrue();
            AppSettings.AutoNormaliseSymbol.Should().BeEmpty();
            AppSettings.CommitAndPushForcedWhenAmend.Value.Should().BeTrue();
            AppSettings.CheckForUpdates.Value.Should().BeTrue();
            AppSettings.CheckForReleaseCandidates.Value.Should().BeFalse();
            AppSettings.UseConsoleEmulatorForCommands.Value.Should().BeFalse();
        }
        finally
        {
            AppSettings.AlwaysShowCheckoutBranchDlg.Value = originalAlwaysShowCheckout;
            AppSettings.UseDefaultCheckoutBranchAction.Value = originalUseLocalChanges;
            AppSettings.DontShowHelpImages.Value = originalDontShowHelpImages;
            AppSettings.AlwaysShowAdvOpt.Value = originalAlwaysShowAdvanced;
            AppSettings.CheckForUpdates.Value = originalCheckForUpdates;
            AppSettings.CheckForReleaseCandidates.Value = originalCheckForReleaseCandidates;
            AppSettings.UseConsoleEmulatorForCommands.Value = originalConsoleEmulator;
            AppSettings.AutoNormaliseBranchName.Value = originalAutoNormalise;
            AppSettings.AutoNormaliseSymbol = originalAutoNormaliseSymbol;
            AppSettings.CommitAndPushForcedWhenAmend.Value = originalForcedPush;
        }
    }

    [AvaloniaTest]
    public void Confirmations_settings_should_preserve_direct_inverted_and_nullable_mappings()
    {
        bool originalAmend = AppSettings.DontConfirmAmend.Value;
        bool originalUndo = AppSettings.DontConfirmUndoLastCommit.Value;
        bool originalCommitIfNoBranch = AppSettings.DontConfirmCommitIfNoBranch.Value;
        bool originalRebase = AppSettings.DontConfirmRebase.Value;
        bool originalFetchAndPrune = AppSettings.DontConfirmFetchAndPruneAll.Value;
        bool originalPushNewBranch = AppSettings.DontConfirmPushNewBranch.Value;
        bool originalAddTrackingRef = AppSettings.DontConfirmAddTrackingRef.Value;
        bool originalDeleteUnmerged = AppSettings.DontConfirmDeleteUnmergedBranch.Value;
        bool originalBranchCheckout = AppSettings.ConfirmBranchCheckout.Value;
        bool? originalAutoPopAfterPull = AppSettings.AutoPopStashAfterPull;
        bool? originalAutoPopAfterCheckout = AppSettings.AutoPopStashAfterCheckoutBranch;
        bool originalStashDrop = AppSettings.DontConfirmStashDrop.Value;
        bool originalResolveConflicts = AppSettings.DontConfirmResolveConflicts.Value;
        bool originalCommitAfterConflicts = AppSettings.DontConfirmCommitAfterConflictsResolved.Value;
        bool originalSecondAbort = AppSettings.DontConfirmSecondAbortConfirmation.Value;
        bool? originalUpdateSubmodules = AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value;
        bool originalSwitchWorktree = AppSettings.DontConfirmSwitchWorktree.Value;
        try
        {
            AppSettings.DontConfirmAmend.Value = false;
            AppSettings.DontConfirmUndoLastCommit.Value = true;
            AppSettings.DontConfirmCommitIfNoBranch.Value = false;
            AppSettings.DontConfirmRebase.Value = true;
            AppSettings.DontConfirmFetchAndPruneAll.Value = false;
            AppSettings.DontConfirmPushNewBranch.Value = true;
            AppSettings.DontConfirmAddTrackingRef.Value = false;
            AppSettings.DontConfirmDeleteUnmergedBranch.Value = true;
            AppSettings.ConfirmBranchCheckout.Value = true;
            AppSettings.AutoPopStashAfterPull.Value = null;
            AppSettings.AutoPopStashAfterCheckoutBranch.Value = true;
            AppSettings.DontConfirmStashDrop.Value = false;
            AppSettings.DontConfirmResolveConflicts.Value = true;
            AppSettings.DontConfirmCommitAfterConflictsResolved.Value = false;
            AppSettings.DontConfirmSecondAbortConfirmation.Value = true;
            AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value = null;
            AppSettings.DontConfirmSwitchWorktree.Value = false;

            ConfirmationsSettingsPage page = new();
            page.LoadSettings();
            CheckBox amend = page.FindControl<CheckBox>("chkAmend")!;
            CheckBox undoLastCommit = page.FindControl<CheckBox>("chkUndoLastCommitConfirmation")!;
            CheckBox commitIfNoBranch = page.FindControl<CheckBox>("chkCommitIfNoBranch")!;
            CheckBox rebaseOnTop = page.FindControl<CheckBox>("chkRebaseOnTopOfSelectedCommit")!;
            CheckBox fetchAndPruneAll = page.FindControl<CheckBox>("chkFetchAndPruneAllConfirmation")!;
            CheckBox pushNewBranch = page.FindControl<CheckBox>("chkPushNewBranch")!;
            CheckBox addTrackingRef = page.FindControl<CheckBox>("chkAddTrackingRef")!;
            CheckBox deleteUnmergedBranch = page.FindControl<CheckBox>("chkBranchDeleteUnmerged")!;
            CheckBox branchCheckout = page.FindControl<CheckBox>("chkBranchCheckoutConfirmation")!;
            CheckBox autoPopStashAfterPull = page.FindControl<CheckBox>("chkAutoPopStashAfterPull")!;
            CheckBox autoPopStashAfterCheckout = page.FindControl<CheckBox>("chkAutoPopStashAfterCheckout")!;
            CheckBox confirmStashDrop = page.FindControl<CheckBox>("chkConfirmStashDrop")!;
            CheckBox resolveConflicts = page.FindControl<CheckBox>("chkResolveConflicts")!;
            CheckBox commitAfterConflictsResolved = page.FindControl<CheckBox>("chkCommitAfterConflictsResolved")!;
            CheckBox secondAbort = page.FindControl<CheckBox>("chkSecondAbortConfirmation")!;
            CheckBox updateModules = page.FindControl<CheckBox>("chkUpdateModules")!;
            CheckBox switchWorktree = page.FindControl<CheckBox>("chkSwitchWorktree")!;

            amend.IsChecked.Should().BeTrue();
            undoLastCommit.IsChecked.Should().BeFalse();
            commitIfNoBranch.IsChecked.Should().BeTrue();
            rebaseOnTop.IsChecked.Should().BeFalse();
            fetchAndPruneAll.IsChecked.Should().BeTrue();
            pushNewBranch.IsChecked.Should().BeFalse();
            addTrackingRef.IsChecked.Should().BeTrue();
            deleteUnmergedBranch.IsChecked.Should().BeFalse();
            branchCheckout.IsChecked.Should().BeTrue();
            autoPopStashAfterPull.IsChecked.Should().BeNull();
            autoPopStashAfterCheckout.IsChecked.Should().BeFalse();
            confirmStashDrop.IsChecked.Should().BeTrue();
            resolveConflicts.IsChecked.Should().BeFalse();
            commitAfterConflictsResolved.IsChecked.Should().BeTrue();
            secondAbort.IsChecked.Should().BeFalse();
            updateModules.IsChecked.Should().BeNull();
            switchWorktree.IsChecked.Should().BeTrue();

            amend.IsChecked = false;
            undoLastCommit.IsChecked = null;
            commitIfNoBranch.IsChecked = false;
            rebaseOnTop.IsChecked = true;
            fetchAndPruneAll.IsChecked = false;
            pushNewBranch.IsChecked = true;
            addTrackingRef.IsChecked = false;
            deleteUnmergedBranch.IsChecked = true;
            branchCheckout.IsChecked = false;
            autoPopStashAfterPull.IsChecked = true;
            autoPopStashAfterCheckout.IsChecked = null;
            confirmStashDrop.IsChecked = false;
            resolveConflicts.IsChecked = true;
            commitAfterConflictsResolved.IsChecked = false;
            secondAbort.IsChecked = true;
            updateModules.IsChecked = false;
            switchWorktree.IsChecked = false;
            page.SaveSettings();

            AppSettings.DontConfirmAmend.Value.Should().BeTrue();
            AppSettings.DontConfirmUndoLastCommit.Value.Should().BeFalse("the original Checked getter treats Indeterminate as checked");
            AppSettings.DontConfirmCommitIfNoBranch.Value.Should().BeTrue();
            AppSettings.DontConfirmRebase.Value.Should().BeFalse();
            AppSettings.DontConfirmFetchAndPruneAll.Value.Should().BeTrue();
            AppSettings.DontConfirmPushNewBranch.Value.Should().BeFalse();
            AppSettings.DontConfirmAddTrackingRef.Value.Should().BeTrue();
            AppSettings.DontConfirmDeleteUnmergedBranch.Value.Should().BeFalse();
            AppSettings.ConfirmBranchCheckout.Value.Should().BeFalse();
            AppSettings.AutoPopStashAfterPull.Value.Should().BeFalse();
            AppSettings.AutoPopStashAfterCheckoutBranch.Value.Should().BeNull();
            AppSettings.DontConfirmStashDrop.Value.Should().BeTrue();
            AppSettings.DontConfirmResolveConflicts.Value.Should().BeFalse();
            AppSettings.DontConfirmCommitAfterConflictsResolved.Value.Should().BeTrue();
            AppSettings.DontConfirmSecondAbortConfirmation.Value.Should().BeFalse();
            AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value.Should().BeTrue();
            AppSettings.DontConfirmSwitchWorktree.Value.Should().BeTrue();
        }
        finally
        {
            AppSettings.DontConfirmAmend.Value = originalAmend;
            AppSettings.DontConfirmUndoLastCommit.Value = originalUndo;
            AppSettings.DontConfirmCommitIfNoBranch.Value = originalCommitIfNoBranch;
            AppSettings.DontConfirmRebase.Value = originalRebase;
            AppSettings.DontConfirmFetchAndPruneAll.Value = originalFetchAndPrune;
            AppSettings.DontConfirmPushNewBranch.Value = originalPushNewBranch;
            AppSettings.DontConfirmAddTrackingRef.Value = originalAddTrackingRef;
            AppSettings.DontConfirmDeleteUnmergedBranch.Value = originalDeleteUnmerged;
            AppSettings.ConfirmBranchCheckout.Value = originalBranchCheckout;
            AppSettings.AutoPopStashAfterPull.Value = originalAutoPopAfterPull;
            AppSettings.AutoPopStashAfterCheckoutBranch.Value = originalAutoPopAfterCheckout;
            AppSettings.DontConfirmStashDrop.Value = originalStashDrop;
            AppSettings.DontConfirmResolveConflicts.Value = originalResolveConflicts;
            AppSettings.DontConfirmCommitAfterConflictsResolved.Value = originalCommitAfterConflicts;
            AppSettings.DontConfirmSecondAbortConfirmation.Value = originalSecondAbort;
            AppSettings.DontConfirmUpdateSubmodulesOnCheckout.Value = originalUpdateSubmodules;
            AppSettings.DontConfirmSwitchWorktree.Value = originalSwitchWorktree;
        }
    }

    [AvaloniaTest]
    public void Advanced_and_confirmations_settings_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        AdvancedSettingsPage advanced = new();
        ConfirmationsSettingsPage confirmations = new();

        advanced.AddTranslationItems(translation);
        confirmations.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(AdvancedSettingsPage), "$this", "Text", "Advanced");
        translation.Received(1).AddTranslationItem(
            nameof(AdvancedSettingsPage), "CheckoutGB", "Text", "Checkout");
        translation.Received(1).AddTranslationItem(
            nameof(AdvancedSettingsPage), "chkConsoleEmulator", "ToolTipText", Arg.Is<string>(text =>
                text.Contains("command progress dialogs", StringComparison.Ordinal)));
        translation.Received(1).AddTranslationItem(
            nameof(AdvancedSettingsPage), "chkAutoNormaliseBranchName", "ToolTipText", Arg.Is<string>(text =>
                text.Contains("git branch naming rules", StringComparison.Ordinal)));
        translation.Received(1).AddTranslationItem(
            nameof(ConfirmationsSettingsPage), "$this", "Text", "Confirmations");
        translation.Received(1).AddTranslationItem(
            nameof(ConfirmationsSettingsPage), "gbConfirmations", "Text", "Confirm actions");
        translation.Received(1).AddTranslationItem(
            nameof(ConfirmationsSettingsPage), "lblGroupConflictResolution", "Text", "Rebase / conflict resolution:");
        translation.Received(1).AddTranslationItem(
            nameof(ConfirmationsSettingsPage), "chkAutoPopStashAfterPull", "Text",
            "Apply stashed changes after successful pull (else stash will be popped automatically)");
    }

    [AvaloniaTest]
    public void Simple_help_display_should_apply_its_title_and_content_when_opened()
    {
        SimpleHelpDisplayDialog dialog = new()
        {
            DialogTitle = "Arguments help",
            ContentText = "{WorkingDir}",
        };
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            dialog.Title.Should().Be("Arguments help");
            dialog.ContentTextBox.Text.Should().Be("{WorkingDir}");
            dialog.ContentTextBox.CaretIndex.Should().Be(0);
            dialog.ClientSize.Should().Be(new Size(299, 439));
            dialog.CanResize.Should().BeTrue();
            dialog.CanMinimize.Should().BeFalse();
            dialog.CanMaximize.Should().BeFalse();
            dialog.ShowInTaskbar.Should().BeFalse();
            dialog.Icon.Should().BeNull();
            dialog.TryFindResource("GitExtensionsWindowTextBrush", dialog.ActualThemeVariant, out object? foreground).Should().BeTrue();
            dialog.ContentTextBox.Foreground.Should().BeSameAs(foreground);
            dialog.TryFindResource("GitExtensionsKnownColorInfoBrush", dialog.ActualThemeVariant, out object? background).Should().BeTrue();
            dialog.ContentTextBox.Background.Should().BeSameAs(background);
            dialog.ContentTextBox.IsReadOnly.Should().BeTrue();
            dialog.ContentTextBox.AcceptsReturn.Should().BeTrue();
            dialog.ContentTextBox.TextWrapping.Should().Be(TextWrapping.Wrap);
            ScrollViewer.GetHorizontalScrollBarVisibility(dialog.ContentTextBox)
                .Should().Be(Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            ScrollBar vertical = dialog.ContentTextBox.GetVisualDescendants().OfType<ScrollBar>()
                .Single(bar => bar.Orientation == Avalonia.Layout.Orientation.Vertical);
            vertical.IsEffectivelyVisible.Should().BeTrue();
            vertical.AllowAutoHide.Should().BeFalse();
            vertical.Maximum.Should().Be(0);
            dialog.Width = 200;
            dialog.Height = 160;
            Dispatcher.UIThread.RunJobs();
            dialog.ContentTextBox.Bounds.Should().Be(new Rect(0, 0, 200, 160));
            dialog.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            dialog.Close();
        }
    }

    private static IConsoleEmulator CreateConsoleEmulator(
        string name,
        string displayName,
        IReadOnlyCollection<string> themes)
    {
        IConsoleEmulator emulator = Substitute.For<IConsoleEmulator>();
        emulator.Name.Returns(name);
        emulator.DisplayName.Returns(displayName);
        emulator.AvailableThemes.Returns(themes);
        return emulator;
    }

    private static RevisionLinksSettingsPage CreateEditableRevisionLinksPage(CommonLogic logic, IGitModule module)
    {
        SettingsPageHostMock host = new(new CheckSettingsLogic(logic));
        GitUI.GitUICommands commands = new(EmptyServiceProvider.Instance, module);
        RevisionLinksSettingsPage page = SettingsPageBase.Create<RevisionLinksSettingsPage>(host, commands);
        SettingsPageHeader header = (SettingsPageHeader)page.GuiControl;
        header.FindControl<RadioButton>("LocalRB")!.IsChecked = true;
        return page;
    }

    [AvaloniaTest]
    public void Settings_tree_should_cycle_search_matches_on_enter_release()
    {
        SettingsTreeViewUserControl tree = new();
        TestPage first = new("First", "matching option");
        TestPage second = new("Second", "matching option");
        tree.AddSettingsPage(first, parentPageReference: null, icon: null);
        tree.AddSettingsPage(second, parentPageReference: null, icon: null);

        Window window = new() { Content = tree, Width = 320, Height = 300 };
        window.Show();
        try
        {
            TreeView pages = tree.FindControl<TreeView>("treeView1")!;
            TextBox search = tree.FindControl<TextBox>("textBoxFind")!;
            search.Text = "matching";
            Dispatcher.UIThread.RunJobs();
            tree.GotoPage(first.PageReference);

            KeyEventArgs enterDown = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
            search.RaiseEvent(enterDown);
            enterDown.Handled.Should().BeTrue();
            pages.SelectedItem.Should().BeAssignableTo<TreeViewItem>().Which.Tag.Should().BeSameAs(first);

            search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
            pages.SelectedItem.Should().BeAssignableTo<TreeViewItem>().Which.Tag.Should().BeSameAs(second);

            search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Enter });
            pages.SelectedItem.Should().BeAssignableTo<TreeViewItem>().Which.Tag.Should().BeSameAs(first);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Settings_tree_should_preserve_root_replacement_navigation_and_search()
    {
        SettingsTreeViewUserControl tree = new();
        TestPage rootPage = new("Root settings", "root keyword");
        TestPage childPage = new("Child page", "searchable option");
        SettingsPageReference rootReference = new SettingsPageReferenceByType(typeof(RootGroup));

        tree.AddSettingsPage(new RootGroup(), parentPageReference: null, icon: null);
        tree.AddSettingsPage(rootPage, rootReference, icon: null, asRoot: true);
        tree.AddSettingsPage(childPage, rootReference, icon: null);

        List<SettingsPageSelectedEventArgs> selections = [];
        tree.SettingsPageSelected += (_, e) => selections.Add(e);

        Window window = new() { Content = tree, Width = 320, Height = 300 };
        window.Show();
        try
        {
            tree.GotoPage(childPage.PageReference);
            selections.Should().ContainSingle();
            selections[0].SettingsPage.Should().BeSameAs(childPage);
            selections[0].IsTriggeredByGoto.Should().BeTrue();

            tree.GotoPage(new TestPageReference(Guid.NewGuid()));
            selections.Should().ContainSingle("an unknown page reference must not fall back to the first root");

            tree.GotoPage(rootPage.PageReference);
            selections.Should().HaveCount(2);
            selections[1].SettingsPage.Should().BeSameAs(rootPage);

            tree.GotoPage(childPage.PageReference);

            TextBox search = tree.FindControl<TextBox>("textBoxFind")
                ?? throw new InvalidOperationException("Settings search box was not created.");
            search.Text = "searchable";
            Dispatcher.UIThread.RunJobs();

            TreeViewItem childNode = (tree.FindControl<TreeView>("treeView1")
                    ?? throw new InvalidOperationException("Settings tree was not created."))
                .Items.OfType<TreeViewItem>().Single()
                .Items.OfType<TreeViewItem>().Single();
            childNode.Classes.Should().Contain("settings-search-match");

            search.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            childNode.Classes.Should().NotContain("settings-search-match");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Settings_tree_should_publish_the_first_page_inside_nested_groups_once(bool goToPage)
    {
        SettingsTreeViewUserControl control = new();
        RootGroup root = new();
        InnerGroup inner = new();
        TestPage leaf = new("Leaf settings");
        control.AddSettingsPage(root, parentPageReference: null, icon: null);
        control.AddSettingsPage(inner, root.PageReference, icon: null);
        control.AddSettingsPage(leaf, inner.PageReference, icon: null);
        List<SettingsPageSelectedEventArgs> selections = [];
        control.SettingsPageSelected += (_, args) => selections.Add(args);
        Window window = new() { Content = control, Width = 320, Height = 300 };
        try
        {
            window.Show();
            TreeView tree = control.FindControl<TreeView>("treeView1")!;
            TreeViewItem rootNode = (TreeViewItem)tree.Items[0]!;
            TreeViewItem innerNode = (TreeViewItem)rootNode.Items[0]!;
            TreeViewItem leafNode = (TreeViewItem)innerNode.Items[0]!;
            if (goToPage)
            {
                control.GotoPage(root.PageReference);
            }
            else
            {
                tree.SelectedItem = rootNode;
            }

            SettingsPageSelectedEventArgs selected = selections.Should().ContainSingle().Which;
            selected.SettingsPage.Should().BeSameAs(leaf);
            selected.IsTriggeredByGoto.Should().Be(goToPage);
            tree.SelectedItem.Should().BeSameAs(leafNode);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void SettingsPageBase_should_run_shared_bindings_and_track_loading_state()
    {
        TestSettingsPage page = new();
        TestBinding binding = new();
        page.AddControlBinding(binding);
        page.AttachHost(new TestHost());

        page.LoadSettings();
        binding.LoadCount.Should().Be(1);
        page.WasLoadingDuringLoad.Should().BeTrue();
        page.SettingsLoaded.Should().BeTrue();

        page.SaveSettings();
        binding.SaveCount.Should().Be(1);
    }

    [AvaloniaTest]
    public void SettingsPageBase_should_search_visible_enabled_text_in_breadth_first_order()
    {
        TestSettingsPage page = new()
        {
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = " First " },
                    new Border
                    {
                        Child = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = "Second" },
                                new Border
                                {
                                    IsVisible = false,
                                    Child = new TextBlock { Text = "Hidden descendant" },
                                },
                            },
                        },
                    },
                    new TextBox { Text = "Third" },
                    new NumericUpDown { Value = 42 },
                    new StackPanel
                    {
                        IsEnabled = false,
                        Children = { new CheckBox { Content = "Disabled descendant" } },
                    },
                },
            },
        };

        page.GetSearchKeywords().Should().Equal("Test", "First", "Third", "Second");
        page.GetSearchKeywords().Should().NotContain("Hidden descendant");
        page.GetSearchKeywords().Should().NotContain("Disabled descendant");
    }

    [AvaloniaTest]
    public void SettingsPageBase_should_find_a_page_by_combining_its_title_and_a_field_caption()
    {
        using DetailedSettingsPage page = new();
        SettingsTreeViewUserControl tree = new();
        tree.AddSettingsPage(page, parentPageReference: null, icon: null);
        Window window = new() { Content = tree, Width = 320, Height = 300 };
        window.Show();
        try
        {
            TextBox search = tree.FindControl<TextBox>("textBoxFind")!;
            TreeViewItem node = tree.FindControl<TreeView>("treeView1")!.Items.OfType<TreeViewItem>().Single();
            search.Text = "detailed prompt";
            Dispatcher.UIThread.RunJobs();
            node.Classes.Should().Contain("settings-search-match");

            search.Text = "detailed missing";
            Dispatcher.UIThread.RunJobs();
            node.Classes.Should().NotContain("settings-search-match");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void SettingsPageBase_should_bind_native_combo_through_StringComboBoxAdapter()
    {
        ISetting<string> setting = Substitute.For<ISetting<string>>();
        setting.FullPath.Returns("section.choice");
        setting.Default.Returns("one");
        ComboBox comboBox = new() { ItemsSource = new[] { "one", "two", "three" } };
        TestSettingsPage page = new();
        page.Settings.SetValue("section.choice", "two");
        page.Bind(setting, comboBox);

        page.LoadSettings();
        comboBox.SelectedItem.Should().Be("two");

        comboBox.SelectedItem = "three";
        page.SaveSettings();
        page.Settings.GetValue("section.choice").Should().Be("three");
    }

    private sealed class RootGroup : GroupSettingsPage
    {
        public RootGroup()
            : base("Root")
        {
        }
    }

    private sealed class InnerGroup : GroupSettingsPage
    {
        public InnerGroup()
            : base("Inner group")
        {
        }
    }

    private sealed class TestPage(string title, params string[] keywords) : ISettingsPage
    {
        public Control GuiControl { get; } = new Border();

        public bool IsInstantSavePage { get; init; }

        public Action? WhenShown { get; init; }

        public SettingsPageReference PageReference { get; } = new TestPageReference(Guid.NewGuid());

        public int LoadCount { get; private set; }

        public int SaveCount { get; private set; }

        public Exception? SaveException { get; set; }

        public string GetTitle() => title;

        public IEnumerable<string> GetSearchKeywords() => keywords;

        public void OnPageShown()
        {
            WhenShown?.Invoke();
        }

        public void LoadSettings()
        {
            LoadCount++;
        }

        public void SaveSettings()
        {
            SaveCount++;
            if (SaveException is not null)
            {
                throw SaveException;
            }
        }
    }

    private sealed class TestPageReference(Guid id) : SettingsPageReference
    {
        public override bool Equals(object? obj) => obj is TestPageReference other && other.Id == Id;

        public override int GetHashCode() => Id.GetHashCode();

        private Guid Id { get; } = id;
    }

    private sealed class TestSettingsPage : SettingsPageBase
    {
        private readonly TestSettingsSource _settings = new();

        public TestSettingsPage()
            : base(EmptyServiceProvider.Instance)
        {
            Text = "Test";
        }

        public bool WasLoadingDuringLoad { get; private set; }

        public bool SettingsLoaded => IsSettingsLoaded;

        public TestSettingsSource Settings => _settings;

        public void AttachHost(ISettingsPageHost host) => Init(host);

        public void Bind(ISetting<string> setting, ComboBox comboBox) => AddSettingBinding(setting, comboBox);

        protected override SettingsSource GetCurrentSettings()
        {
            WasLoadingDuringLoad = IsLoadingSettings;
            return _settings;
        }
    }

    private sealed class TestBinding : ISettingControlBinding
    {
        public int LoadCount { get; private set; }

        public int SaveCount { get; private set; }

        public string Caption() => string.Empty;

        public WinFormsShims.Control GetControl() => new();

        public GitExtensions.Extensibility.Settings.ISetting GetSetting()
            => throw new NotSupportedException();

        public void LoadSetting(SettingsSource settings) => LoadCount++;

        public void SaveSetting(SettingsSource settings) => SaveCount++;
    }

    private sealed class TestSettingsSource : SettingsSource
    {
        private readonly Dictionary<string, string?> _values = [];

        public override string? GetValue(string name)
            => _values.GetValueOrDefault(name);

        public override void SetValue(string name, string? value)
        {
            _values[name] = value;
        }
    }

    private sealed class TestHost : ISettingsPageHost
    {
        public List<SettingsPageReference> GotoPages { get; } = [];

        public CheckSettingsLogic CheckSettingsLogic => throw new NotSupportedException();

        public void GotoPage(SettingsPageReference settingsPageReference)
        {
            GotoPages.Add(settingsPageReference);
        }

        public void LoadAll()
        {
        }

        public void SaveAll()
        {
        }
    }

    private sealed class StubMessageBoxHost : WinFormsShims.IMessageBoxHost
    {
        public List<(string Caption, string Text)> Messages { get; } = [];

        public WinFormsShims.DialogResult Show(
            WinFormsShims.IWin32Window? owner,
            string? text,
            string? caption,
            WinFormsShims.MessageBoxButtons buttons,
            WinFormsShims.MessageBoxIcon icon,
            WinFormsShims.MessageBoxDefaultButton defaultButton)
        {
            Messages.Add((caption ?? string.Empty, text ?? string.Empty));
            return WinFormsShims.DialogResult.OK;
        }
    }
}
