using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Git;
using GitCommands.Remotes;
using GitCommands.Submodules;
using GitExtensions.Extensibility.Git;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.Compat;
using GitUI.LeftPanel;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitExtensionsTests;

// parity-scaffolding: Emit one independent state verdict per view in the isolated designer.
public sealed partial class PreviewabilityTests
{
    [Test]
    public Task State_audit_should_measure_the_realized_controls_in_each_view() => RunViewAuditAsync(async () =>
    {
        AppSettings.ThemeId = ThemeId.DefaultLight;
        AppSettings.ThemeVariations = ThemeVariations.None;
        AvaloniaThemeSettings.ApplyAppSettings();
        SetDesignMode(true);
        // Opening settings and toggling destructive options can ask for confirmation in the isolated audit.
        WinFormsShims.IMessageBoxHost messages = Substitute.For<WinFormsShims.IMessageBoxHost>();
        messages.Show(default, default, default, default, default, default).ReturnsForAnyArgs(WinFormsShims.DialogResult.No);
        WinFormsShims.ShimHost.MessageBoxHost = messages;
        using JoinableTaskContext context = new();
        int passed = 0;
        foreach (ViewDescriptor view in GetViewDescriptors(includeAllProjects: true))
        {
            ComponentStateDriver? driver = null;
            List<(string Path, ComponentStateDriver Measurement)> consumers = [];
            PreviewabilityResult result = RenderPreview(view, (host, content) =>
            {
                driver = new ComponentStateDriver(host);
                // Designer construction needs no command context, but editing a live filter schedules work.
                ThreadHelper.JoinableTaskContext = context;
                try
                {
                    driver.Inspect(content);

                    // Each code-only control gets its own measurement in the real view, including its template children.
                    foreach (Control control in content.GetLogicalDescendants().OfType<Control>().Distinct().Where(child =>
                        child is GitUI.CommandsDialogs.Menus.WorkingDirectoryToolStripSplitButton
                            or GitUI.CommandsDialogs.ToolStripPushButton or GitUI.UserControls.CaseSensitiveComboBox))
                    {
                        ComponentStateDriver consumer = new(host);
                        consumer.Inspect(control);
                        consumers.Add(($"{view.Path}#{control.Name}", consumer));
                    }
                }
                finally
                {
                    ThreadHelper.JoinableTaskContext = null!;
                }
            });
            List<string> issues = [.. driver?.Issues ?? []];
            if (result.Status != "passed")
            {
                issues.Add($"{result.Status}: {result.ErrorMessage}");
            }

            bool success = result.Status == "passed" && driver?.Passed == true;
            if (view.Path.EndsWith("/Editor/FileViewer.axaml", StringComparison.Ordinal))
            {
                issues.Should().BeEmpty();
                driver!.Checks.Should().Contain(check => check.Contains("#nextChangeButton pressed GitExtensionsNativeToolStripButtonPressedBrush"));
                driver.Checks.Should().Contain(check => check.Contains("#encodingToolStripComboBox selected foreground"));
                driver.Checks.Should().Contain(check => check.Contains("FileViewerTextArea# focused selection"));
            }

            string? requiredCheck = Path.GetFileName(view.Path) switch
            {
                "ExceptionDetails.axaml" => "TreeViewItem# expanded GitExtensionsWindowTextBrush",
                "FormGitCommandLog.axaml" => "#LogOutput read only GitExtensionsKnownColorControlLightBrush",
                "FormApplyPatch.axaml" => "#SolveMergeConflicts enabled GitExtensionsMergeConflictsBackgroundBrush",
                "FormResetCurrentBranch.axaml" => "#Soft radio surface GitExtensionsResetSoftBackgroundBrush",
                "HelpToolStripMenuItem.axaml" => "#userManualToolStripMenuItem hover GitExtensionsNativeMenuSelectedBackgroundBrush",
                "PatchGrid.axaml" => "#Patches disabled item GitExtensionsDisabledForegroundBrush",
                "SimpleHelpDisplayDialog.axaml" => "#textBox1 disabled background GitExtensionsControlBackgroundBrush",
                _ => null,
            };
            if (requiredCheck is not null)
            {
                issues.Should().BeEmpty(view.Path);
                driver!.Checks.Should().Contain(check => check.Contains(requiredCheck), view.Path);
            }

            if (success)
            {
                passed++;
            }

            foreach ((string path, ComponentStateDriver measurement) in consumers)
            {
                await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
                {
                    Path = path,
                    Frame = result.Status,
                    measurement.Controls,
                    measurement.Checked,
                    measurement.Checks,
                    measurement.Issues,
                    Passed = result.Status == "passed" && measurement.Passed,
                }));
            }

            await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
            {
                view.Path,
                Frame = result.Status,
                Controls = driver?.Controls ?? 0,
                Checked = driver?.Checked ?? 0,
                Checks = driver?.Checks,
                Issues = issues,
                Passed = success,
            }));
        }

        passed.Should().BeGreaterThan(0);
        SetDesignMode(false);
        ThreadHelper.JoinableTaskContext = context;
        try
        {
            await MeasureRepositoryNodesAsync();
        }
        finally
        {
            ThreadHelper.JoinableTaskContext = null!;
        }
    });

    // This populated scope supplies consumer evidence only. It cannot replace the whole-view verdict above.
    private static async Task MeasureRepositoryNodesAsync()
    {
        AppSettings.RepoObjectsTreeShowBranches.Value = true;
        AppSettings.RepoObjectsTreeShowRemotes.Value = true;
        AppSettings.RepoObjectsTreeShowTags.Value = true;
        AppSettings.RepoObjectsTreeShowStashes.Value = true;
        AppSettings.RepoObjectsTreeShowWorktrees.Value = true;
        AppSettings.RepoObjectsTreeShowSubmodules.Value = true;
        using RepoObjectsTree control = new();
        Window host = new() { Content = control, Width = 520, Height = 820 };
        try
        {
            host.Show();
            IGitModule module = Substitute.For<IGitModule>();
            control.SetRefs(
                [
                    new GitRef(module, ObjectId.Random(), "refs/heads/main", ""),
                    new GitRef(module, ObjectId.Random(), "refs/heads/topic/work", ""),
                    new GitRef(module, ObjectId.Random(), "refs/heads/topic/next", ""),
                    new GitRef(module, ObjectId.Random(), "refs/bisect/bad", ""),
                    new GitRef(module, ObjectId.Random(), "refs/remotes/origin/main", "origin"),
                    new GitRef(module, ObjectId.Random(), "refs/tags/v1", ""),
                ],
                [new GitRevision(ObjectId.Random()) { ReflogSelector = "refs/stash@{0}", Subject = "On main: saved work" }],
                "main",
                enabledRemotes: [new Remote("origin", "https://example.test/origin.git", "https://example.test/origin.git")],
                disabledRemotes: [new Remote("inactive", "https://example.test/inactive.git", "https://example.test/inactive.git")],
                Substitute.For<IConfigFileRemoteSettingsManager>());
            RepoObjectsTree.TestAccessor accessor = control.GetTestAccessor();
            string path = Path.Combine(Environment.CurrentDirectory, "repository");
            accessor.SetWorktrees(
                [
                    new GitWorktree(path, GitWorktreeHeadType.Branch, "1111111111111111111111111111111111111111", "main", IsDeleted: false),
                    new GitWorktree(Path.Combine(path, "trees", "feature"), GitWorktreeHeadType.Branch, "2222222222222222222222222222222222222222", "topic/work", IsDeleted: false),
                ], path);
            module.WorkingDir.Returns(path);
            module.GetTopModule().Returns(module);
            module.SuperprojectModule.Returns((IGitModule?)null);
            accessor.SetSubmodules(new SubmoduleInfoResult
            {
                Module = module,
                TopProject = new SubmoduleInfo("repository (main)", path, bold: true),
                AllSubmodules =
                {
                    new SubmoduleInfo("modules/library (main)", Path.Combine(path, "modules", "library"), bold: false),
                },
            });
            TreeView tree = accessor.TreeView;
            ExpandChildren(tree);
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
            using WriteableBitmap frame = host.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("The populated repository tree did not render.");
            HasPaintedContent(frame).Should().BeTrue();
            ComponentStateDriver driver = new(host);
            driver.Inspect(tree);
            await TestContext.Out.WriteLineAsync("state-audit " + JsonSerializer.Serialize(new
            {
                Path = "src/app/GitUI.Avalonia/LeftPanel/RepoObjectsTree.axaml#treeMain",
                Frame = "passed",
                driver.Controls,
                driver.Checked,
                driver.Checks,
                driver.Issues,
                driver.Passed,
            }));
            driver.Issues.Should().BeEmpty();
            driver.Checks.Should().Contain(check => check.Contains("BranchPathNode# expanded"));
            driver.Checks.Should().Contain(check => check.Contains("BasePathNode#BranchPathNode expanded"));
            driver.Checks.Should().Contain(check => check.Contains("BisectNode# selected background"));
            driver.Checks.Should().Contain(check => check.Contains("RemoteRepoFolderNode# expanded"));
            driver.Checks.Should().Contain(check => check.Contains("LocalBranchNode# selected background"));
            driver.Checks.Should().Contain(check => check.Contains("RemoteBranchNode# inactive selection"));
            driver.Checks.Should().Contain(check => check.Contains("WorktreeNode# disabled item"));
            driver.Checks.Should().Contain(check => check.Contains("SubmoduleFolderNode# expanded"));
        }
        finally
        {
            host.Close();
        }

        static void ExpandChildren(ItemsControl parent)
        {
            foreach (TreeViewItem child in parent.Items.OfType<TreeViewItem>().Where(item => item.ItemCount > 0))
            {
                child.IsExpanded = true;
                ExpandChildren(child);
            }
        }
    }

    [AvaloniaTest]
    public void State_driver_should_measure_button_and_edit_template_parts()
    {
        Button button = new() { Content = "Action" };
        TextBox editor = new() { Text = "Original", IsReadOnly = true };
        HyperlinkButton link = new() { Content = "Link", Classes = { "gitextensions-native-link-label" } };
        NumericUpDown number = new() { Value = 10 };
        HyperlinkButton plain = new() { Content = "Privacy" };
        XhtmlTextBlock block = new();
        block.SetXHTMLText("Revision");
        StackPanel content = new() { Children = { button, editor, link, number, plain, block } };
        Window host = new() { Content = content };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            ComponentStateDriver driver = new(host);
            driver.Inspect(content);
            driver.Issues.Should().BeEmpty();
            driver.Passed.Should().BeTrue();
            driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsControlPressedBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("read only GitExtensionsReadOnlyTextInputBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsNativeLinkActiveBrush"));
            driver.Checks.Count(entry => entry.Contains("disabled arrow GitExtensionsDisabledForegroundBrush")).Should().Be(2);
            block.SelectionStart.Should().Be(block.SelectionEnd);
            block.GetPlainText().Should().Be("Revision");
            editor.IsReadOnly.Should().BeTrue();
            editor.Text.Should().Be("Original");
            button.IsEnabled.Should().BeTrue();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void State_driver_should_measure_viewer_selection_split_parts_and_scroll_arrows()
    {
        FileViewerTextEditor editor = new() { Text = "Original", IsReadOnly = true, Height = 80, Classes = { "gitextensions-diff-editor" } };
        IconSplitButton split = new() { Content = "Filter", Classes = { "gitextensions-toolbar-button" } };
        ScrollBar scroll = new() { Height = 140, AllowAutoHide = false, Maximum = 100, ViewportSize = 10 };
        Button tool = new() { Content = "Diff", Classes = { "gitextensions-toolbar-button" } };
        ToggleButton toggle = new() { Content = "Check", IsChecked = true, Classes = { "gitextensions-toolbar-button" } };
        IconDropDownButton dropDown = new() { Content = "More", Classes = { "gitextensions-toolbar-button" } };
        IconDropDownButton nativeDropDown = new() { Content = "Menu", UseNativeToolStripLayout = true, Classes = { "gitextensions-toolbar-button" } };
        StackPanel content = new() { Children = { editor, split, scroll, tool, toggle, dropDown, nativeDropDown } };
        using InitializedTestForm form = new() { Content = content, Width = 480, Height = 360 };
        form.Show();
        Dispatcher.UIThread.RunJobs();
        editor.Select(1, 3);

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("focused selection GitExtensionsSelectionBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PrimaryButton enabled GitExtensionsTransparentBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_SecondaryButton enabled GitExtensionsTransparentBrush"));
        driver.Checks.Count(entry => entry.Contains("disabled arrow GitExtensionsNativeScrollBarThumbBrush")).Should().BeGreaterThanOrEqualTo(2);
        editor.IsReadOnly.Should().BeTrue();
        scroll.Value.Should().Be(0);
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PageUpButton pressed page GitExtensionsTransparentBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("#PART_PageDownButton pressed page GitExtensionsTransparentBrush"));
        toggle.IsChecked.Should().BeTrue();
        driver.Checks.Should().Contain(entry => entry.Contains("ToggleButton# checked GitExtensionsToolStripCheckedBackgroundBrush"));
        editor.SelectedText.Should().Be("rig");
        editor.Text.Should().Be("Original");
    }

    [AvaloniaTest]
    public void State_driver_should_distinguish_editable_and_list_only_combo_focus()
    {
        ComboBox editable = new() { IsEditable = true, Items = { "origin" }, SelectedIndex = 0 };
        ComboBox list = new() { Items = { "origin" }, SelectedIndex = 0 };
        StackPanel content = new() { Children = { editable, list } };
        using InitializedTestForm form = new() { Content = content };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("focus border GitExtensionsHighlightBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("focus border GitExtensionsControlBorderBrush"));
    }

    [AvaloniaTest]
    public void State_driver_should_measure_selection_and_drop_down()
    {
        ListBox list = new() { Items = { "First", "Second" }, SelectedIndex = 1 };
        ComboBox combo = new() { IsEditable = true, Items = { "A", "B" }, SelectedIndex = 0 };
        ListBox grid = new() { Items = { "Row" }, Classes = { "gitextensions-data-grid-rows" } };
        StackPanel content = new() { Children = { list, combo, grid } };
        Window host = new() { Content = content, Width = 320, Height = 240 };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            ComponentStateDriver driver = new(host);
            driver.Inspect(content);
            driver.Issues.Should().BeEmpty();
            driver.Passed.Should().BeTrue();
            driver.Checks.Should().Contain(entry => entry.Contains("selected background GitExtensionsNativeSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("inactive selection GitExtensionsInactiveSelectionBackgroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("selected foreground GitExtensionsHighlightForegroundBrush"));
            driver.Checks.Should().Contain(entry => entry.Contains("inactive selection GitExtensionsDataGridViewSelectionBackgroundBrush"));
            list.SelectedIndex.Should().Be(1);
            combo.SelectedIndex.Should().Be(0);
            combo.IsDropDownOpen.Should().BeFalse();
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaTest]
    public void State_driver_should_realize_empty_and_hidden_lists_and_restore_their_sources()
    {
        string[] source = [];
        ListBox list = new() { ItemsSource = source, Height = 64, Classes = { "gitextensions-data-grid-rows" } };
        TreeView tree = new() { Height = 64, Classes = { "gitextensions-native-tree" } };
        Button button = new() { Content = "Action", IsVisible = false };
        StackPanel content = new() { Children = { list, tree, button }, IsEnabled = false };
        using InitializedTestForm form = new() { Content = content, Width = 360, Height = 300 };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        ComponentStateDriver driver = new(form);
        driver.Inspect(content);
        driver.Issues.Should().BeEmpty();
        driver.Checks.Should().Contain(entry => entry.Contains("selected background GitExtensionsDataGridViewSelectionBackgroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("selected foreground GitExtensionsFileStatusSelectionForegroundBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("expanded GitExtensionsWindowTextBrush"));
        driver.Checks.Should().Contain(entry => entry.Contains("pressed GitExtensionsControlPressedBackgroundBrush"));
        list.ItemsSource.Should().BeSameAs(source);
        list.SelectedIndex.Should().Be(-1);
        tree.ItemsSource.Should().BeNull();
        tree.ItemCount.Should().Be(0);
        button.IsVisible.Should().BeFalse();
        content.IsEnabled.Should().BeFalse();
    }

    [AvaloniaTest]
    public void State_driver_should_reject_a_broken_shared_pressed_style()
    {
        Application app = Application.Current!;
        using AppSettingsTestScope settings = new();
        Style mutation = new(selector => selector.OfType<CheckBox>().Class(":pressed"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Magenta) },
        };
        try
        {
            AppSettings.ThemeId = ThemeId.DefaultLight;
            AvaloniaThemeSettings.ApplyAppSettings();
            ComponentStateDriver baseline = Probe();
            baseline.Issues.Should().BeEmpty();
            baseline.Passed.Should().BeTrue();
            baseline.Checks.Should().Contain(entry => entry.Contains("NativeTogglePressedBrush"));
            app.Styles.Add(mutation);
            ComponentStateDriver changed = Probe();
            changed.Passed.Should().BeFalse();
            changed.Issues.Should().Contain(issue => issue.Contains("pressed expected GitExtensionsNativeTogglePressedBrush"));
        }
        finally
        {
            app.Styles.Remove(mutation);
            settings.Dispose();
            AvaloniaThemeSettings.ApplyAppSettings();
        }

        return;

        static ComponentStateDriver Probe()
        {
            CheckBox toggle = new() { Content = "Caption", IsThreeState = true };
            Window host = new() { Content = toggle };
            try
            {
                host.Show();
                Dispatcher.UIThread.RunJobs();
                ComponentStateDriver driver = new(host);
                driver.Inspect(toggle);
                return driver;
            }
            finally
            {
                host.Close();
            }
        }
    }
}
