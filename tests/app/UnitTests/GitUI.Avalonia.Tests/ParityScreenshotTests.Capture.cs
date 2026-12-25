using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using GitCommands;
using GitCommands.Settings;
using GitCommands.UserRepositoryHistory;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtensions.ParityCapture;
using GitExtUtils;
using GitExtUtils.GitUI.Theming;
using GitUI;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.AboutBoxDialog;
using GitUI.CommandsDialogs.BrowseDialog;
using GitUI.CommandsDialogs.BrowseDialog.DashboardControl;
using GitUI.CommandsDialogs.CommitDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.Editor;
using GitUI.HelperDialogs;
using GitUI.SpellChecker;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using PortableDateColumnProvider = GitUI.UserControls.RevisionGrid.Columns.DateColumnProvider;
using WinFormsFont = GitExtensions.Shims.WinForms.Font;

namespace GitExtensionsTests;

public sealed partial class ParityScreenshotTests
{
    private const string CapturePlanEnvironmentVariable = "GITEXT_CAPTURE_PARITY_PLAN";
    // parity-scaffolding: Isolate renderer-hostile capture matrix cells in separate processes.
    private const string CaptureScaleEnvironmentVariable = "GITEXT_CAPTURE_PARITY_SCALE";
    private const string CaptureThemeEnvironmentVariable = "GITEXT_CAPTURE_PARITY_THEME";
    private const string P02Category = "P0_2";

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [Category("P8.6i.126")]
    public async Task Capture_history_should_seed_the_same_category_independently_of_prior_Dashboard_cells(bool dashboardFirst)
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using CaptureContext context = new();
        if (dashboardFirst)
        {
            Dashboard dashboard = new();
            await PrepareViewAsync(dashboard, context);
            IUserRepositoriesListController controller = context.Commands.GetRequiredService<IUserRepositoriesListController>();
            (IReadOnlyList<RecentRepoInfo> recent, IReadOnlyList<RecentRepoInfo> favourites) = controller.PreRenderRepositories(string.Empty);
            recent.Should().ContainSingle(item => item.Repo.Path == context.Module.WorkingDir);
            favourites.Should().ContainSingle(item => item.Repo.Path == context.Module.WorkingDir && item.Repo.Category == "Development");
        }

        FormBrowse browse = new(context.Commands, new BrowseArguments());
        try
        {
            await PrepareViewAsync(browse, context);
            GitUI.Compat.WinFormsControls.ToolStripDropDownItem favourites = new();
            context.Commands.GetRequiredService<IRepositoryHistoryUIService>().PopulateFavouriteRepositoriesMenu(favourites);
            favourites.Items.OfType<MenuItem>().SelectMany(category => category.Items.OfType<MenuItem>())
                .Select(item => (Repository)item.Tag!).Should().ContainSingle(item => item.Path == context.Module.WorkingDir
                && item.Category == "Development",
                "Browse and Dashboard must receive the same explicit native-reference history input");
        }
        finally
        {
            browse.Close();
        }
    }

    [Test]
    [Category(P02Category)]
    public void Filter_toolbar_capture_host_should_match_the_native_AutoSize_viewport()
    {
        GetCaptureSize(typeof(FilterToolBar)).Should().Be((551, 25));
    }

    [AvaloniaTest]
    [Category("P8.6i.126")]
    public async Task FormSettings_capture_should_preserve_product_compilation_visibility()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        using CaptureContext context = new();
        FormSettings form = new(context.Commands);
        try
        {
            bool discardVisible = form.GetTestAccessor().DiscardButton.IsVisible;
            await PrepareViewAsync(form, context);
            form.GetTestAccessor().DiscardButton.IsVisible.Should().Be(discardVisible);
        }
        finally
        {
            form.Close();
        }
    }

    [Test]
    [Category(P02Category)]
    public void Generic_search_capture_hosts_should_use_the_declared_shell_sizes()
    {
        GetCaptureSize(typeof(SearchControl<string>)).Should().Be((64, 23));
        GetCaptureSize(typeof(SearchWindow<string>)).Should().Be((325, 213));
    }

    [Test]
    [Category(P02Category)]
    public void Diff_patch_capture_hosts_should_use_96_dpi_designer_dimensions()
    {
        GetCaptureSize(typeof(BranchSelector)).Should().Be((322, 58));
        GetCaptureSize(typeof(FileViewer)).Should().Be((757, 518));
        GetCaptureSize(typeof(FormDiff)).Should().Be((1042, 685));
        // WinForms AutoSize contracts the 110-pixel Designer client to 106 pixels with the runtime font.
        GetCaptureSize(typeof(FormCompareToBranch)).Should().Be((434, 106));
        GetCaptureSize(typeof(FormFormatPatch)).Should().Be((824, 532));
    }

    [Test]
    [Category(P02Category)]
    public void Repository_workflow_capture_hosts_should_use_source_runtime_dimensions()
    {
        GetCaptureSize(typeof(FormAddFiles)).Should().Be((443, 65));
        GetCaptureSize(typeof(FormApplyPatch)).Should().Be((711, 436));
        GetCaptureSize(typeof(FormArchive)).Should().Be((594, 571));
        GetCaptureSize(typeof(FormCherryPick)).Should().Be((614, 332));
        GetCaptureSize(typeof(FormClone)).Should().Be((647, 372));
        GetCaptureSize(typeof(FormInit)).Should().Be((542, 190));
        GetCaptureSize(typeof(FormMergeBranch)).Should().Be((783, 424));
        GetCaptureSize(typeof(FormRebase)).Should().Be((1034, 461));
    }

    [Test]
    [Category(P02Category)]
    public void Commit_capture_host_should_use_the_96_dpi_designer_client_size()
    {
        GetCaptureSize(typeof(FormCommit)).Should().Be((918, 644));
    }

    [Test]
    [Category(P02Category)]
    public void Blame_log_capture_hosts_should_use_96_dpi_designer_dimensions()
    {
        GetCaptureSize(typeof(FormBlame)).Should().Be((784, 762));
        GetCaptureSize(typeof(FormLog)).Should().Be((750, 529));
        GetCaptureSize(typeof(FormGitCommandLog)).Should().Be((659, 470));
    }

    [Test]
    [Category(P02Category)]
    public void Repository_operation_capture_hosts_should_use_native_96_dpi_client_dimensions()
    {
        GetCaptureSize(typeof(FormFileHistory)).Should().Be((748, 444));
        // The source FormStash Designer is authored at 192 DPI; these are its native-96 client dimensions.
        GetCaptureSize(typeof(FormStash)).Should().Be((708, 520));
    }

    [Test]
    [Category(P02Category)]
    public void Ignore_editor_capture_hosts_should_use_96_dpi_designer_dimensions()
    {
        GetCaptureSize(typeof(FormAddToGitIgnore)).Should().Be((599, 341));
        GetCaptureSize(typeof(FormGitIgnore)).Should().Be((634, 623));
        GetCaptureSize(typeof(FormGitAttributes)).Should().Be((634, 474));
        GetCaptureSize(typeof(FormMailMap)).Should().Be((634, 474));
    }

    [Test]
    [Category(P02Category)]
    public void Repository_maintenance_capture_hosts_should_use_native_96_dpi_client_dimensions()
    {
        GetCaptureSize(typeof(FormCleanupRepository)).Should().Be((434, 582));
        GetCaptureSize(typeof(FormBisect)).Should().Be((248, 169));
        GetCaptureSize(typeof(FormSparseWorkingCopy)).Should().Be((784, 561));
    }

    [Test]
    [Category(P02Category)]
    public void Branch_operation_capture_hosts_should_use_native_96_dpi_runtime_dimensions()
    {
        GetCaptureSize(typeof(FormCreateBranch)).Should().Be((570, 386));
        GetCaptureSize(typeof(FormCheckoutBranch)).Should().Be((724, 185));
        GetCaptureSize(typeof(FormDeleteBranch)).Should().Be((412, 91));
        GetCaptureSize(typeof(FormRenameBranch)).Should().Be((484, 42));
        GetCaptureSize(typeof(FormDeleteRemoteBranch)).Should().Be((403, 152));
        GetCaptureSize(typeof(FormResetAnotherBranch)).Should().Be((545, 347));
    }

    [Test]
    [Category(P02Category)]
    public void Remote_operation_capture_hosts_should_use_native_96_dpi_client_dimensions()
    {
        GetCaptureSize(typeof(FormPull)).Should().Be((941, 525));
        GetCaptureSize(typeof(FormPush)).Should().Be((584, 290));
        GetCaptureSize(typeof(FormRemotes)).Should().Be((934, 306));
    }

    [Test]
    [Category(P02Category)]
    public void Commit_template_settings_capture_host_should_use_native_96_dpi_runtime_dimensions()
    {
        GetCaptureSize(typeof(FormCommitTemplateSettings)).Should().Be((698, 361));
    }

    [Test]
    [Category(P02Category)]
    public void Settings_shell_capture_host_should_use_native_96_dpi_client_dimensions()
    {
        GetCaptureSize(typeof(FormSettings)).Should().Be((958, 746));
    }

    [Test]
    [Category(P02Category)]
    public void Help_about_capture_hosts_should_use_native_96_dpi_runtime_dimensions()
    {
        GetCaptureSize(typeof(FormAbout)).Should().Be((601, 318));
        GetCaptureSize(typeof(EnvironmentInfo)).Should().Be((346, 123));
        GetCaptureSize(typeof(FormCommandlineHelp)).Should().Be((394, 662));
        GetCaptureSize(typeof(FormDonate)).Should().Be((508, 237));
        GetCaptureSize(typeof(FormChangeLog)).Should().Be((849, 411));
        GetCaptureSize(typeof(FormOpenDirectory)).Should().Be((615, 77));
        GetCaptureSize(typeof(FormContributors)).Should().Be((624, 442));
    }

    [Test]
    [Category(P02Category)]
    public void Settings_page_capture_hosts_should_use_native_96_dpi_runtime_dimensions()
    {
        GetCaptureSize(typeof(BlameViewerSettingsPage)).Should().Be((341, 272));
        GetCaptureSize(typeof(CommitDialogSettingsPage)).Should().Be((1014, 950));
        GetCaptureSize(typeof(FormBrowseRepoSettingsPage)).Should().Be((738, 438));
        GetCaptureSize(typeof(ShellExtensionSettingsPage)).Should().Be((1502, 331));
        GetCaptureSize(typeof(FormChooseTranslation)).Should().Be((800, 539));
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_measure_named_controls_from_their_nearest_semantic_owner()
    {
        Window window = new() { Width = 320, Height = 160 };
        Canvas layout = new() { Margin = new Thickness(32, 24, 0, 0) };
        Button command = new() { Name = "btnCommand", Width = 75, Height = 25 };
        layout.Children.Add(command);
        window.Content = layout;
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(320, 160));
        CaptureNode commandNode = Flatten(surface.Root).Single(node => node.FieldName == command.Name);

        commandNode.BoundsDip.Should().Be(
            new CaptureRectangleF { X = 32, Y = 24, Width = 75, Height = 25 });
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_apply_generated_designer_metadata_to_window_roots()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        FormBrowse form = new() { Width = 923, Height = 573 };
        form.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(form, renderScale: 1)
            .ReadPrimary(form, new PixelSize(923, 573));
        CaptureNode toolPanel = Flatten(surface.Root).Single(node => node.FieldName == "toolPanel");
        toolPanel.Dock.Should().Be("Fill");
        toolPanel.Anchor.Should().Equal("Top", "Left");
        CaptureThicknessF emptyThickness = new() { Left = 0, Top = 0, Right = 0, Bottom = 0 };
        toolPanel.Margin.Dip.Should().Be(emptyThickness);
        toolPanel.Padding.Dip.Should().Be(emptyThickness);
        toolPanel.TabIndex.Should().Be(1);
        form.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_source_root_and_text_client_semantics()
    {
        TextBox editor = new() { Name = "txtValue", Width = 100, Height = 23 };
        Window window = new() { Width = 320, Height = 160, Content = editor };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(320, 160));
        CaptureNode editorNode = surface.Root.Children.Should().ContainSingle().Subject;

        surface.Root.TabIndex.Should().Be(0);
        surface.Root.TabStop.Should().BeTrue();
        editorNode.FieldName.Should().Be(editor.Name);
        editorNode.ClientSizeDip.Should().Be(new CaptureSizeF { Width = 96, Height = 19 });
        editorNode.ClientSizePx.Should().Be(new CaptureSize { Width = 96, Height = 19 });
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_label_and_group_text_without_template_children()
    {
        Label label = new() { Name = "lblValue", Content = "_Value" };
        StackPanel content = new() { Name = "contentPanel", Children = { label } };
        GroupBox group = new() { Name = "valueGroup", Header = "Group", Content = content };
        Window window = new() { Width = 320, Height = 160, Content = group };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(320, 160));
        CaptureNode groupNode = Flatten(surface.Root).Single(node => node.FieldName == group.Name);
        CaptureNode labelNode = Flatten(surface.Root).Single(node => node.FieldName == label.Name);

        groupNode.Text.Should().Be("Group");
        groupNode.Children.Should().ContainSingle(node => node.FieldName == content.Name);
        labelNode.Text.Should().Be("&Value");
        labelNode.Children.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_selected_tab_content_once_under_its_tab_item()
    {
        TextBox editor = new() { Name = "txtEditor", Text = "Content" };
        TabItem firstTab = new() { Name = "tabPage1", Header = "First", Content = editor };
        TabItem secondTab = new() { Name = "tabPage2", Header = "Second", Content = new TextBlock { Text = "Other" } };
        TabControl tabs = new() { Name = "tabControl1" };
        tabs.Items.Add(firstTab);
        tabs.Items.Add(secondTab);
        tabs.SelectedItem = firstTab;
        Window window = new() { Width = 320, Height = 160, Content = tabs };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(320, 160));
        CaptureNode[] nodes = Flatten(surface.Root).ToArray();

        nodes.Select(node => node.FieldName ?? node.Type).Should().ContainSingle(
            name => name == editor.Name,
            string.Join(", ", nodes.Select(node => $"{node.Id}={node.FieldName ?? node.Type}")));
        nodes.Single(node => node.FieldName == editor.Name).Id.Should().Contain("/tabPage1/");
        window.Close();
    }

    [Test]
    [Category(P02Category)]
    public void Capture_plan_should_define_the_shared_acceptance_matrix()
    {
        CapturePlan plan = CapturePlan.Load(GetCapturePlanPath());

        plan.Scales.Should().Equal(100, 125, 150, 200);
        plan.Themes.Select(theme => theme.Id).Should().Equal("light", "dark", "parity-custom");
        plan.Components.Select(component => component.TypeName).Should().Equal(
            "GitUI.CommandsDialogs.FormDiff",
            "GitUI.CommandsDialogs.FormCompareToBranch",
            "GitUI.CommandsDialogs.FormFormatPatch");
        plan.Components.Should().OnlyContain(component => component.States.Any(state => state.Kind == CaptureStateKind.Normal));
        plan.Components.Single(component => component.TypeName.EndsWith("FormDiff", StringComparison.Ordinal))
            .States.Select(state => state.Kind).Should().Contain(CaptureStateKind.Checked);
        plan.Components.Single(component => component.TypeName.EndsWith("FormCompareToBranch", StringComparison.Ordinal))
            .TextValues["Branches"].Should().Be("feature/visual-parity");
        plan.Components.Single(component => component.TypeName.EndsWith("FormFormatPatch", StringComparison.Ordinal))
            .TextValues["OutputPath"].Should().Be("patch-output");
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Capture_text_seeding_should_preserve_composite_editors()
    {
        EditNetSpell editor = new() { Name = "bodyEditor" };
        CaptureComponentPlan component = new()
        {
            TypeName = typeof(EditNetSpell).FullName!,
            TextValues = new Dictionary<string, string> { [editor.Name] = "Parity body" },
            States = [new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal }],
        };
        TextBox textBox = editor.GetSpellTestAccessor().TextBox;
        object? content = editor.Content;

        ApplyTextValues(editor, component);

        editor.Text.Should().Be("Parity body");
        editor.GetSpellTestAccessor().TextBox.Should().BeSameAs(textBox);
        editor.Content.Should().BeSameAs(content);
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Capture_text_seeding_should_close_an_editable_combo_popup()
    {
        ComboBox comboBox = new() { Name = "Branches", IsEditable = true, IsDropDownOpen = true };
        CaptureComponentPlan component = new()
        {
            TypeName = typeof(ComboBox).FullName!,
            TextValues = new Dictionary<string, string> { [comboBox.Name] = "feature/reset-target" },
            States = [new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal }],
        };

        ApplyTextValues(comboBox, component);

        comboBox.Text.Should().Be("feature/reset-target");
        comboBox.IsDropDownOpen.Should().BeFalse();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Capture_text_seeding_should_prefer_the_source_owner_field_over_a_nested_name()
    {
        DuplicateNameTextHost host = new();
        CaptureComponentPlan component = new()
        {
            TypeName = typeof(DuplicateNameTextHost).FullName!,
            TextValues = new Dictionary<string, string> { ["_textEditor"] = "Owner text" },
            States = [new CaptureStatePlan { Id = "normal", Kind = CaptureStateKind.Normal }],
        };

        ApplyTextValues(host, component);

        host.OwnerEditor.Text.Should().Be("Owner text");
        host.NestedEditor.Text.Should().Be("Nested text");
    }

    [Test]
    [Category(P02Category)]
    public void EditNetSpell_capture_host_should_scale_the_96_dpi_Designer_dimensions()
    {
        GetPlannedCaptureHostSize(typeof(EditNetSpell), 100).Should().Be((385.25, 335.25));
        GetPlannedCaptureHostSize(typeof(EditNetSpell), 125).Should().Be((385, 335.4));
        GetPlannedCaptureHostSize(typeof(EditNetSpell), 150).Should().Be((385.5, 335.5));
        GetPlannedCaptureHostSize(typeof(EditNetSpell), 200).Should().Be((385.625, 335.625));
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_canonical_shared_schema()
    {
        Window window = new() { Width = 320, Height = 120 };
        Grid content = new();
        TextBox txtValue = new() { Name = "txtValue", Text = "Parity" };
        content.Children.Add(txtValue);
        window.Content = content;
        window.Show();
        window.SetRenderScaling(1.25);
        Dispatcher.UIThread.RunJobs();

        WriteableBitmap frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("The headless window did not render.");
        AvaloniaControlTreeReader reader = new(window, 1.25);
        CaptureDocument document = CreateDocument(
            window,
            reader.ReadPrimary(window, frame.PixelSize),
            frame.PixelSize,
            new CaptureThemePlan { Id = "light", Kind = "builtin", File = "invariant.css", IsBuiltin = true },
            sourceSha256: new string('A', 64),
            scalePercent: 125,
            state: "normal");

        string json = CaptureJson.Serialize(document);
        CaptureDocument roundTripped = CaptureJson.Deserialize(json);

        CaptureJson.Serialize(roundTripped).Should().Be(json);
        roundTripped.Capture.DpiMode.Should().Be(CaptureDpiMode.HeadlessRenderScale);
        roundTripped.Image.CaptureMethod.Should().Be(CaptureMethod.HeadlessSkia);
        Flatten(roundTripped.Surfaces[0].Root)
            .Should().Contain(node => node.FieldName == "txtValue" && node.Text == "Parity");
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_framework_neutral_selection_and_separator_state()
    {
        Window window = new() { Width = 320, Height = 160 };
        ListBox list = new() { ItemsSource = new[] { "Selected" }, SelectedIndex = 0 };
        Separator separator = new();
        window.Content = new StackPanel { Children = { list, separator } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(320, 160));
        CaptureNode listNode = Flatten(surface.Root).Single(node => node.Type == typeof(ListBox).FullName);
        CaptureNode separatorNode = Flatten(surface.Root).Single(node => node.Type == typeof(Separator).FullName);

        listNode.Selected.Should().BeNull("selection belongs to realized items, as it does in the WinForms grid tree");
        separatorNode.Enabled.Should().BeFalse();
        separatorNode.ControlKind.Should().Be("menuItem");
        separatorNode.Selected.Should().BeNull();
        separatorNode.CheckState.Should().BeNull();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_emit_WinForms_shaped_mnemonic_text()
    {
        Window window = new() { Width = 320, Height = 160 };
        MenuItem command = new() { Name = "command", Header = "_Commit & __literal" };
        ContextMenu menu = new() { ItemsSource = new[] { command } };
        Button owner = new() { Name = "owner", Content = "_Open & __literal", ContextMenu = menu };
        Label literal = new() { Name = "literal", Content = new TextBlock { Text = "literal_value" } };
        TranslationCompat.SetConvertMnemonics(literal, false);
        window.Content = new StackPanel { Children = { owner, literal } };
        window.Show();
        menu.Open(owner);
        Dispatcher.UIThread.RunJobs();

        AvaloniaControlTreeReader reader = new(window, renderScale: 1);
        CaptureSurface primary = reader.ReadPrimary(window, new PixelSize(320, 160));
        Control popupRoot = menu.GetLogicalDescendants().OfType<Control>().First();
        CaptureSurface popup = reader.ReadSurface(popupRoot, "popup:0", new PixelRect(0, 0, 320, 160));

        Flatten(primary.Root).Single(node => node.FieldName == "owner").Text.Should().Be("&Open && _literal");
        Flatten(primary.Root).Single(node => node.FieldName == "literal").Text.Should().Be("literal_value");
        Flatten(popup.Root).Single(node => node.Name == "command").Text.Should().Be("&Commit && _literal");
        primary.Root.Text.Should().BeEmpty("WinForms records controls without a text property as empty text");
        Control overlayHost = window.GetVisualDescendants().OfType<Control>()
            .Single(control => control.GetType().Name == "OverlayPopupHost");
        CaptureSurface overlaySurface = reader.ReadSurface(
                overlayHost,
                "popup:host",
                new PixelRect(0, 0, 320, 160));
        overlaySurface.Root.Text.Should().BeNull("the semantic ContextMenu maps to WinForms' textless ContextMenuStrip surface");
        overlaySurface.Root.Type.Should().Be(typeof(ContextMenu).FullName);
        overlaySurface.Root.ControlKind.Should().Be("popup");
        menu.Close();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Avalonia_tree_reader_should_emit_semantic_menu_items_without_template_artifacts()
    {
        Window window = new() { Width = 320, Height = 160 };
        MenuItem child = new()
        {
            Name = "dynamicCommand",
            Header = "_Child",
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = true,
        };
        MenuItem command = new() { Name = "mnuCommand", Header = "_Command", ItemsSource = new[] { child } };
        ContextMenu menu = new() { Name = "menu", ItemsSource = new[] { command } };
        Button owner = new() { Name = "owner", Content = "Owner", ContextMenu = menu };
        window.Content = owner;
        window.Show();
        menu.Open(owner);
        Dispatcher.UIThread.RunJobs();

        Control overlayHost = window.GetVisualDescendants().OfType<Control>()
            .Single(control => control.GetType().Name == "OverlayPopupHost");
        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadSurface(overlayHost, "popup:0", new PixelRect(17, 23, 320, 160));
        CaptureNode[] nodes = Flatten(surface.Root).ToArray();

        surface.Root.BoundsPx.Should().Be(new CaptureRectangle { X = 17, Y = 23, Width = 320, Height = 160 });
        surface.Root.BoundsDip.Should().Be(new CaptureRectangleF { X = 17, Y = 23, Width = 320, Height = 160 });
        surface.Root.Type.Should().Be(typeof(ContextMenu).FullName);
        surface.Root.AutoSize.Should().BeTrue();
        surface.Root.Alignment.Should().BeNull();
        surface.Root.TabIndex.Should().BeNull();
        surface.Root.TabStop.Should().BeNull();
        surface.Root.Focused.Should().BeFalse();
        surface.Root.Expanded.Should().BeTrue();
        surface.Root.BorderWidthDip.Should().BeNull();
        nodes.Should().ContainSingle(node => node.Name == "mnuCommand");
        nodes.Should().ContainSingle(node => node.Name == "dynamicCommand" && node.FieldName == null);
        nodes.Single(node => node.Name == "mnuCommand").CheckState.Should().Be("Unchecked");
        nodes.Single(node => node.Name == "dynamicCommand").CheckState.Should().Be("Checked");
        nodes.Should().NotContain(node => node.Type != null && node.Type.Contains("AccessText", StringComparison.Ordinal));
        CaptureNode commandNode = nodes.Single(node => node.Name == "mnuCommand");
        commandNode.AutoSize.Should().BeTrue();
        commandNode.Alignment.Should().Be("MiddleCenter");
        commandNode.TabIndex.Should().BeNull();
        commandNode.TabStop.Should().BeNull();
        commandNode.BorderWidthDip.Should().BeNull();
        commandNode.CornerRadiusDip.Should().BeNull();
        commandNode.Colors.SelectionBackground.Should().NotBeNull();
        commandNode.Colors.DisabledForeground.Should().NotBeNull();
        command.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        CaptureSurface submenuSurface = window.GetVisualDescendants().OfType<Control>()
            .Where(control => control.GetType().Name == "OverlayPopupHost")
            .Select(control => new AvaloniaControlTreeReader(window, renderScale: 1)
                .ReadSurface(control, "popup:submenu", new PixelRect(0, 0, 320, 160)))
            .Single(surface => surface.Root.Type.Contains("OverlayPopupHost", StringComparison.Ordinal));
        submenuSurface.Root.Font!.Family.Should().Be(command.FontFamily.Name);
        submenuSurface.Root.Font.SizePoints.Should().Be(8.5m);
        submenuSurface.Root.Colors.Background.Should().NotBeNull();
        submenuSurface.Root.Colors.DisabledForeground.Should().NotBeNull();
        Flatten(submenuSurface.Root).Should().ContainSingle(node => node.Name == "dynamicCommand");
        command.IsSubMenuOpen = false;
        menu.Close();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Avalonia_tree_reader_should_emit_closed_submenu_separator_as_not_visible()
    {
        Window window = new() { Width = 320, Height = 160 };
        Separator separator = new() { Name = "sepChild" };
        MenuItem parent = new()
        {
            Name = "mnuParent",
            Header = "Parent",
            ItemsSource = new Control[]
            {
                new MenuItem { Name = "mnuChild", Header = "Child" },
                separator
            }
        };
        ContextMenu menu = new() { ItemsSource = new[] { parent } };
        Button owner = new() { Content = "Owner", ContextMenu = menu };
        window.Content = owner;
        window.Show();
        menu.Open(owner);
        Dispatcher.UIThread.RunJobs();

        Control overlayHost = window.GetVisualDescendants().OfType<Control>()
            .Single(control => control.GetType().Name == "OverlayPopupHost");
        CaptureNode[] nodes = Flatten(new AvaloniaControlTreeReader(window, renderScale: 1)
                .ReadSurface(overlayHost, "popup:0", new PixelRect(0, 0, 320, 160))
                .Root)
            .ToArray();

        nodes.Single(node => node.Name == "mnuParent").Visible.Should().BeTrue();
        nodes.Single(node => node.Name == "mnuChild").Visible.Should().BeFalse();
        nodes.Single(node => node.Name == "sepChild").Visible.Should().BeFalse();
        menu.Close();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_tree_reader_should_treat_controls_under_a_transparent_overflow_host_as_not_visible()
    {
        Button overflowItem = new() { Name = "tsbtnAdvancedFilter", Content = "Advanced filter" };
        StackPanel overflowHost = new() { Opacity = 0, Children = { overflowItem } };
        Window window = new() { Width = 200, Height = 80, Content = overflowHost };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        CaptureSurface surface = new AvaloniaControlTreeReader(window, renderScale: 1)
            .ReadPrimary(window, new PixelSize(200, 80));

        Flatten(surface.Root).Single(node => node.FieldName == overflowItem.Name).Visible.Should().BeFalse();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    [Category("P8.6h.3b.2b.2b.2b.5")]
    public void Avalonia_tree_reader_should_emit_revision_grid_layout_and_effective_state_semantics()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        RevisionGridControl revisionGrid = new();
        revisionGrid.FindControl<ListBox>("_gridView")!.ItemsSource =
            new[] { new GitRevision(ObjectId.Random()) { Subject = "Captured revision" } };
        Window window = new() { Width = 682, Height = 235, Content = revisionGrid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        ListBox gridView = revisionGrid.FindControl<ListBox>("_gridView")
            ?? throw new InvalidOperationException("The revision grid list was not created.");
        using (AvaloniaControlStateDriver.Apply(
                   revisionGrid,
                   new CaptureStatePlan
                   {
                       Id = "revision-grid.focus",
                       Kind = CaptureStateKind.Focus,
                       TargetField = "_gridView"
                   }))
        {
            CaptureSurface enabledSurface = new AvaloniaControlTreeReader(revisionGrid, renderScale: 1)
                .ReadPrimary(revisionGrid, new PixelSize(682, 235));
            CaptureNode rootNode = enabledSurface.Root;
            CaptureNode gridNode = rootNode.Children.Single(node => node.FieldName == "_gridView");

            rootNode.BorderStyle.Should().Be("None");
            rootNode.Anchor.Should().Equal("Top", "Left");
            rootNode.Dock.Should().Be("None");
            rootNode.AutoSize.Should().BeFalse();
            rootNode.Alignment.Should().BeNull();
            rootNode.TabIndex.Should().Be(0);
            rootNode.TabStop.Should().BeTrue();
            rootNode.Expanded.Should().BeNull();
            gridNode.BorderStyle.Should().Be("None");
            gridNode.Anchor.Should().Equal("Top", "Left");
            gridNode.Dock.Should().Be("Fill");
            gridNode.AutoSize.Should().BeFalse();
            gridNode.Alignment.Should().BeNull();
            gridNode.TabIndex.Should().Be(0);
            gridNode.TabStop.Should().BeTrue();
            gridNode.Focused.Should().BeTrue();
            gridNode.Expanded.Should().BeNull();
            decimal resolvedRowHeight = decimal.Round((decimal)RevisionGridControl.GetRowHeight(revisionGrid), 4);
            gridNode.ItemHeightDip.Should().Be(resolvedRowHeight);

            ContextMenu contextMenu = new() { ItemsSource = new[] { new MenuItem { Header = "Command" } } };
            gridView.ContextMenu = contextMenu;
            contextMenu.Open(gridView);
            Dispatcher.UIThread.RunJobs();
            CaptureNode popupOwnerNode = new AvaloniaControlTreeReader(revisionGrid, renderScale: 1)
                .ReadPrimary(revisionGrid, new PixelSize(682, 235))
                .Root.Children.Single(node => node.FieldName == "_gridView");
            popupOwnerNode.Focused.Should().BeTrue("an owned menu retains WinForms-equivalent grid focus");
            contextMenu.Close();
        }

        revisionGrid.IsEnabled = false;
        Dispatcher.UIThread.RunJobs();
        CaptureNode disabledGridNode = new AvaloniaControlTreeReader(revisionGrid, renderScale: 1)
            .ReadPrimary(revisionGrid, new PixelSize(682, 235))
            .Root.Children.Single(node => node.FieldName == "_gridView");
        disabledGridNode.Enabled.Should().BeFalse("child state must include inherited Avalonia disablement");
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    [TestCase(false)]
    [TestCase(true)]
    public void Avalonia_state_driver_should_respect_context_menu_cancellation(bool cancel)
    {
        ContextMenu menu = new() { ItemsSource = new[] { new MenuItem { Header = "Action" } } };
        Button owner = new() { Name = "btnMenu", Content = "Menu", ContextMenu = menu };
        Window window = new() { Width = 300, Height = 200, Content = owner };
        int openingCount = 0;
        menu.Opening += (_, e) =>
        {
            openingCount++;
            e.Cancel = cancel;
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            CaptureStatePlan state = new() { Id = "menu.open", Kind = CaptureStateKind.MenuOpen, TargetField = "btnMenu" };
            if (cancel)
            {
                Action capture = () => AvaloniaControlStateDriver.Apply(window, state);
                capture.Should().Throw<AvaloniaCaptureStateUnsupportedException>().WithMessage("*declined to open*");
                menu.IsOpen.Should().BeFalse();
            }
            else
            {
                using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(window, state);
                menu.IsOpen.Should().BeTrue();
                driver.PopupSurfaceRoots.Should().ContainSingle();
            }

            openingCount.Should().Be(1);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category(P02Category)]
    [TestCase(false)]
    [TestCase(true)]
    public void Avalonia_state_driver_should_allow_actual_DropDown_population_and_restore_genuinely_empty_popups(bool populateOnOpening)
    {
        ComboBox comboBox = new() { Name = "cbxLazy", Width = 220 };
        Window window = new() { Width = 320, Height = 180, Content = comboBox };
        int openingCount = 0;
        comboBox.DropDownOpened += (_, _) =>
        {
            openingCount++;
            if (populateOnOpening)
            {
                comboBox.ItemsSource = new[] { "feature/filter", "main" };
            }
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            comboBox.ItemCount.Should().Be(0);
            comboBox.IsDropDownOpen.Should().BeFalse();
            CaptureStatePlan state = new()
            {
                Id = "lazy-combo.open",
                Kind = CaptureStateKind.MenuOpen,
                TargetField = comboBox.Name,
            };
            if (populateOnOpening)
            {
                using (AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(window, state))
                {
                    comboBox.IsDropDownOpen.Should().BeTrue();
                    comboBox.Items.Cast<string>().Should().Equal("feature/filter", "main");
                    Control popupRoot = driver.PopupSurfaceRoots.Should().ContainSingle().Subject;
                    popupRoot.IsEffectivelyVisible.Should().BeTrue();
                    popupRoot.Bounds.Width.Should().BeGreaterThan(0);
                    popupRoot.Bounds.Height.Should().BeGreaterThan(0);
                    using WriteableBitmap? frame = window.CaptureRenderedFrame();
                    frame.Should().NotBeNull();
                }

                comboBox.IsDropDownOpen.Should().BeFalse();
            }
            else
            {
                Action capture = () => AvaloniaControlStateDriver.Apply(window, state);
                capture.Should().Throw<AvaloniaCaptureStateUnsupportedException>()
                    .WithMessage("*remained unpopulated after opening*");
                comboBox.ItemCount.Should().Be(0);
                comboBox.IsDropDownOpen.Should().BeFalse();
            }

            openingCount.Should().Be(1,
                "the driver must observe the real DropDownOpened event before deciding whether a lazy list is supported");
        }
        finally
        {
            comboBox.IsDropDownOpen = false;
            window.Close();
        }
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_state_driver_should_preserve_the_reference_context_menu_capture_point()
    {
        ContextMenuCaptureHost host = new();
        Window window = new() { Width = 300, Height = 200, Content = host };
        PlacementMode originalPlacement = host.Menu.Placement;
        window.Show();
        Dispatcher.UIThread.RunJobs();

        using (AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(
                   host,
                   new CaptureStatePlan
                   {
                       Id = "menu.open",
                       Kind = CaptureStateKind.MenuOpen,
                       TargetField = "_mainContextMenu"
                   }))
        {
            Control popupRoot = driver.PopupSurfaceRoots.Should().ContainSingle().Subject;
            PixelRect actualBounds = GetScreenBounds(popupRoot, window, renderScale: 1);
            PixelRect captureBounds = driver.GetCaptureBounds(popupRoot, actualBounds);

            captureBounds.Position.Should().Be(new PixelPoint(150, 100));
            captureBounds.Size.Should().Be(actualBounds.Size);
            actualBounds.Y.Should().BeLessThan(captureBounds.Y,
                "the headless overlay slides the popup into its owner instead of preserving the desktop point");
            host.OpeningCount.Should().Be(1);
        }

        host.Menu.Placement.Should().Be(originalPlacement);
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_state_driver_should_apply_supported_states_and_reject_wrong_targets()
    {
        foreach (CaptureStateKind kind in new[]
                 {
                     CaptureStateKind.Focus,
                     CaptureStateKind.Disabled,
                     CaptureStateKind.Hover,
                     CaptureStateKind.Pressed
                 })
        {
            Window window = new() { Width = 240, Height = 100 };
            Button target = new() { Name = "btnTarget", Content = "Target" };
            window.Content = target;
            window.Show();
            Dispatcher.UIThread.RunJobs();

            CaptureStatePlan state = new() { Id = kind.ToString(), Kind = kind, TargetField = "btnTarget" };
            using (AvaloniaControlStateDriver.Apply(window, state))
            {
                switch (kind)
                {
                    case CaptureStateKind.Focus:
                        target.IsFocused.Should().BeTrue();
                        break;
                    case CaptureStateKind.Disabled:
                        target.IsEnabled.Should().BeFalse();
                        break;
                    case CaptureStateKind.Hover:
                        target.IsPointerOver.Should().BeTrue();
                        break;
                    case CaptureStateKind.Pressed:
                        target.IsPressed.Should().BeTrue();
                        break;
                }

                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            window.Close();
        }

        Window menuWindow = new() { Width = 240, Height = 100 };
        MenuItem childMenu = new() { Header = "Child" };
        MenuItem parentMenu = new()
        {
            Name = "mnuParent",
            Header = "Parent",
            ItemsSource = new[] { childMenu }
        };
        menuWindow.Content = new Menu { ItemsSource = new[] { parentMenu } };
        menuWindow.Show();
        Dispatcher.UIThread.RunJobs();
        CaptureStatePlan menuState = new()
        {
            Id = "menu.open",
            Kind = CaptureStateKind.MenuOpen,
            TargetField = "mnuParent"
        };
        using (AvaloniaControlStateDriver menuDriver = AvaloniaControlStateDriver.Apply(menuWindow, menuState))
        {
            parentMenu.IsSubMenuOpen.Should().BeTrue();
            menuDriver.PopupSurfaceRoots.Should().ContainSingle(
                "headless Skia renders the real overlay popup host into the owning frame");
            menuDriver.RequiresExternalSurfaceCapture.Should().BeFalse(
                "an overlay popup host is not a separate top-level capture");
            childMenu.IsPointerOver.Should().BeFalse();
            childMenu.IsSelected.Should().BeFalse();
        }

        menuWindow.Close();

        Window comboWindow = new() { Width = 320, Height = 180 };
        ComboBox comboBox = new()
        {
            Name = "cbxTarget",
            ItemsSource = new[] { "main", "feature/visual-parity" },
            SelectedIndex = 0,
            Width = 220,
        };
        comboWindow.Content = comboBox;
        comboWindow.Show();
        Dispatcher.UIThread.RunJobs();
        using (AvaloniaControlStateDriver comboDriver = AvaloniaControlStateDriver.Apply(
                   comboWindow,
                   new CaptureStatePlan
                   {
                       Id = "combo.open",
                       Kind = CaptureStateKind.MenuOpen,
                       TargetField = comboBox.Name,
                   }))
        {
            comboBox.IsDropDownOpen.Should().BeTrue();
            (comboDriver.PopupSurfaceRoots.Count + comboDriver.ExternalTopLevels.Count).Should().BeGreaterThan(0);
            Control popupRoot = comboDriver.PopupSurfaceRoots.Should().ContainSingle().Subject;
            TextBlock caption = comboBox.ContainerFromIndex(0)!.GetVisualDescendants().OfType<TextBlock>().Single();
            double lineHeight = Math.Max(15, caption.TextLayout.Height);
            decimal rowHeight = decimal.Round((decimal)lineHeight, 4);
            double popupHeight = (2 * lineHeight) + 2;
            popupRoot.Bounds.Height.Should().Be(popupHeight);
            PixelRect screenBounds = GetScreenBounds(popupRoot, comboWindow, renderScale: 1);
            screenBounds.Height.Should().Be((int)Math.Round(popupHeight, MidpointRounding.AwayFromZero));
            CaptureNode popupNode = new AvaloniaControlTreeReader(comboWindow, renderScale: 1)
                .ReadSurface(popupRoot, "popup:0", screenBounds)
                .Root;
            popupNode.BorderWidthDip.Should().Be(1);
            popupNode.ItemHeightDip.Should().Be(rowHeight);
            popupNode.BoundsDip.Height.Should().Be(screenBounds.Height);
            popupNode.ClientSizeDip.Height.Should().Be(screenBounds.Height);
            popupNode.Anchor.Should().BeEmpty();
            popupNode.Dock.Should().BeNull();
            popupNode.Children.Should().HaveCount(2);
            popupNode.Children.Should().OnlyContain(item => item.ControlKind == "listItem"
                                                          && item.BoundsDip.Height == rowHeight
                                                          && item.Margin!.Dip.Left == 0
                                                          && item.Margin.Dip.Top == 0
                                                          && item.Margin.Dip.Right == 0
                                                          && item.Margin.Dip.Bottom == 0
                                                          && item.Children.Count == 0);
        }

        comboBox.IsDropDownOpen.Should().BeFalse();
        comboWindow.Close();

        Window longMenuWindow = new() { Width = 240, Height = 100 };
        Button longMenuOwner = new() { Name = "btnLongMenu", Content = "Long menu" };
        longMenuOwner.ContextMenu = new ContextMenu
        {
            ItemsSource = Enumerable.Range(1, 25).Select(index => new MenuItem { Header = $"Item {index}" }).ToArray()
        };
        longMenuWindow.Content = longMenuOwner;
        longMenuWindow.Show();
        Dispatcher.UIThread.RunJobs();
        using (AvaloniaControlStateDriver longMenuDriver = AvaloniaControlStateDriver.Apply(
                   longMenuWindow,
                   new CaptureStatePlan
                   {
                       Id = "long-menu.open",
                       Kind = CaptureStateKind.MenuOpen,
                       TargetField = "btnLongMenu"
                   }))
        {
            longMenuWindow.Height.Should().Be(900);
            longMenuDriver.PopupSurfaceRoots.Should().ContainSingle()
                .Which.Bounds.Height.Should().BeGreaterThan(100);
        }

        longMenuWindow.Close();

        Window flyoutWindow = new() { Width = 240, Height = 100 };
        Button flyoutButton = new()
        {
            Name = "btnFlyout",
            Content = "Flyout",
            Flyout = new MenuFlyout
            {
                ItemsSource = new[] { new MenuItem { Header = "Choice" } }
            }
        };
        TextBox flyoutFocusOwner = new() { Text = "Focus owner" };
        flyoutWindow.Content = new StackPanel { Children = { flyoutFocusOwner, flyoutButton } };
        flyoutWindow.Show();
        Dispatcher.UIThread.RunJobs();
        flyoutFocusOwner.Focus();
        Dispatcher.UIThread.RunJobs();
        CaptureStatePlan flyoutState = new()
        {
            Id = "flyout.open",
            Kind = CaptureStateKind.MenuOpen,
            TargetField = "btnFlyout"
        };
        using (AvaloniaControlStateDriver flyoutDriver = AvaloniaControlStateDriver.Apply(flyoutWindow, flyoutState))
        {
            flyoutButton.Flyout!.IsOpen.Should().BeTrue();
            flyoutDriver.PopupSurfaceRoots.Should().ContainSingle();
            flyoutDriver.RequiresExternalSurfaceCapture.Should().BeFalse();
            flyoutFocusOwner.IsFocused.Should().BeTrue();
        }

        flyoutWindow.Close();

        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        AppSettings.TestAccessor settingsAccessor = AppSettings.GetTestAccessor();
        string originalApplicationExecutablePath = settingsAccessor.ApplicationExecutablePath;
        string originalDictionary = AppSettings.Dictionary;
        Window? hostedEditorWindow = null;
        try
        {
            settingsAccessor.ApplicationExecutablePath = Path.Combine(
                TestContext.CurrentContext.WorkDirectory,
                "GitExtensions.Avalonia.exe");
            AppSettings.Dictionary = "None";
            EditNetSpell hostedEditor = new() { Name = "editHosted" };
            hostedEditorWindow = new Window { Width = 240, Height = 100, Content = hostedEditor };
            hostedEditorWindow.Show();
            Dispatcher.UIThread.RunJobs();
            CaptureStatePlan hostedFocusState = new()
            {
                Id = "hosted.focused",
                Kind = CaptureStateKind.Focus,
                TargetField = "editHosted"
            };
            using (AvaloniaControlStateDriver.Apply(hostedEditorWindow, hostedFocusState))
            {
                hostedEditor.GetSpellTestAccessor().TextBox.IsFocused.Should().BeTrue();
            }

            CaptureStatePlan hostedTextBoxFocusState = new()
            {
                Id = "hosted-textbox.focused",
                Kind = CaptureStateKind.Focus,
                TargetField = "TextBox"
            };
            using (AvaloniaControlStateDriver.Apply(hostedEditorWindow, hostedTextBoxFocusState))
            {
                hostedEditor.GetSpellTestAccessor().TextBox.IsFocused.Should().BeTrue();
            }
        }
        finally
        {
            hostedEditorWindow?.Close();
            AppSettings.Dictionary = originalDictionary;
            settingsAccessor.ApplicationExecutablePath = originalApplicationExecutablePath;
        }

        Button secondTabButton = new() { Name = "btnSecondTab", Content = "Second" };
        TabItem firstTab = new() { Header = "First", Content = "First content" };
        TabItem secondTab = new() { Name = "SecondTab", Header = "Second", Content = secondTabButton };
        TabControl tabs = new() { ItemsSource = new[] { firstTab, secondTab }, SelectedItem = firstTab };
        Window tabWindow = new() { Width = 240, Height = 100, Content = tabs };
        tabWindow.Show();
        Dispatcher.UIThread.RunJobs();
        CaptureStatePlan hiddenTabFocusState = new()
        {
            Id = "second.focused",
            Kind = CaptureStateKind.Focus,
            TargetField = "btnSecondTab"
        };
        using (AvaloniaControlStateDriver.Apply(tabWindow, hiddenTabFocusState))
        {
            tabs.SelectedItem.Should().BeSameAs(secondTab);
            secondTabButton.IsFocused.Should().BeTrue();
        }

        tabs.SelectedItem.Should().BeSameAs(firstTab);

        CaptureStatePlan tabHeaderFocusState = new()
        {
            Id = "second-tab.focused",
            Kind = CaptureStateKind.Focus,
            TargetField = secondTab.Name
        };
        using (AvaloniaControlStateDriver.Apply(tabWindow, tabHeaderFocusState))
        {
            tabs.SelectedItem.Should().BeSameAs(secondTab);
        }

        tabs.SelectedItem.Should().BeSameAs(firstTab);
        tabWindow.Close();

        Window unsupportedWindow = new() { Width = 240, Height = 100 };
        unsupportedWindow.Content = new Button { Name = "btnTarget", Content = "Target" };
        unsupportedWindow.Show();
        CaptureStatePlan unsupportedState = new()
        {
            Id = "checked",
            Kind = CaptureStateKind.Checked,
            TargetField = "btnTarget"
        };

        Action applyUnsupported = () => AvaloniaControlStateDriver.Apply(unsupportedWindow, unsupportedState);

        applyUnsupported.Should().Throw<AvaloniaCaptureStateUnsupportedException>()
            .WithMessage("*ToggleButton*");
        unsupportedWindow.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_state_driver_should_apply_and_restore_the_read_only_text_state()
    {
        Window window = new() { Width = 240, Height = 100 };
        TextBox target = new() { Name = "txtTarget", Text = "Editable" };
        window.Content = target;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        target.Focus();
        Dispatcher.UIThread.RunJobs();
        target.IsKeyboardFocusWithin.Should().BeTrue();

        using (AvaloniaControlStateDriver.Apply(
                   window,
                   new CaptureStatePlan
                   {
                       Id = "read-only",
                       Kind = CaptureStateKind.ReadOnly,
                       TargetField = "txtTarget",
                   }))
        {
            target.IsReadOnly.Should().BeTrue();
            target.IsKeyboardFocusWithin.Should().BeTrue();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }

        target.IsReadOnly.Should().BeFalse();
        window.Close();
    }

    [AvaloniaTest]
    [Category(P02Category)]
    public void Avalonia_state_driver_should_drive_the_single_toggle_inside_a_composite_control()
    {
        GitUI.UserControls.Settings.SettingsCheckBox composite = new();
        Window window = new() { Width = 240, Height = 100, Content = composite };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        CheckBox checkBox = composite.GetTestAccessor().CheckBox;

        using (AvaloniaControlStateDriver.Apply(
                   composite,
                   new CaptureStatePlan
                   {
                       Id = "checked",
                       Kind = CaptureStateKind.Checked,
                   }))
        {
            checkBox.IsChecked.Should().BeTrue();
        }

        checkBox.IsChecked.Should().BeFalse();
        window.Close();
    }

    [AvaloniaTest]
    [Category("P8.6h.3b.2b.2b.2b.4")]
    public void Avalonia_state_driver_should_preserve_selection_when_focus_is_already_within_the_target()
    {
        Window window = new() { Width = 240, Height = 120 };
        ListBox target = new()
        {
            Name = "target",
            ItemsSource = new[] { "first", "selected", "last" },
            SelectedIndex = 1
        };
        window.Content = target;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Control selectedContainer = target.ContainerFromIndex(1)
            ?? throw new InvalidOperationException("The selected item container was not materialized.");
        selectedContainer.Focus();
        Dispatcher.UIThread.RunJobs();

        using (AvaloniaControlStateDriver.Apply(
                   window,
                   new CaptureStatePlan
                   {
                       Id = "focused",
                       Kind = CaptureStateKind.Focus,
                       TargetField = "target"
                   }))
        {
            target.SelectedIndex.Should().Be(1);
        }

        window.Close();
    }

    [Test]
    [Category(P02Category)]
    public void Avalonia_unsupported_manifest_entries_should_not_claim_capture_artifacts()
    {
        CaptureManifestEntry entry = Unsupported(
            "GitUI.FormBrowse",
            "light",
            scalePercent: 125,
            "main-menu.open",
            "External popup capture is unavailable.");

        entry.Status.Should().Be(CaptureStateStatus.Unsupported);
        entry.DpiMode.Should().BeNull();
        entry.CaptureMethod.Should().Be(CaptureMethod.Unsupported);
        entry.ImageFile.Should().BeNull();
        entry.TreeFile.Should().BeNull();
    }

    private static async Task CaptureParityPlanAsync()
    {
        await Task.Run(RunCaptureWithIsolatedSettings);
    }

    private static void RunCaptureWithIsolatedSettings()
    {
        string settingsDirectory = Path.Combine(
            Path.GetTempPath(),
            $"GitExtensions.ParitySettings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(settingsDirectory);
        AppSettings.TestAccessor accessor = AppSettings.GetTestAccessor();
        Lazy<string?> originalApplicationDataPath = accessor.ApplicationDataPath;
        string userSettingsPath = AppSettings.SettingsFilePath;
        SettingsFileSnapshot userSettingsSnapshot = SettingsFileSnapshot.Take(userSettingsPath);
        GitExtensions.Shims.WinForms.IIconExtractor? originalIconExtractor = GitExtensions.Shims.WinForms.ShimHost.IconExtractor;
        FileAssociatedIconProvider iconProvider = new();
        try
        {
            // The capture host, unlike the shipping App, does not install desktop shim services.
            // Use the real platform icon source so file-tree screenshots exercise the same path.
            GitExtensions.Shims.WinForms.ShimHost.IconExtractor = new AssociatedFileIconExtractor();
            iconProvider.ResetCache();
            accessor.ApplicationDataPath = new Lazy<string?>(() => settingsDirectory);
            string settingsPath = AppSettings.SettingsFilePath;
            IsPathContained(settingsPath, settingsDirectory).Should().BeTrue(
                "the capture process must use a temporary settings path");
            using GitExtSettingsCache settingsCache = GitExtSettingsCache.Create(settingsPath);
            DistributedSettings captureSettings = new(
                lowerPriority: null,
                settingsCache,
                SettingLevel.Unknown);
            AppSettings.UsingContainer(captureSettings, () =>
            {
                JoinableTaskContext joinableTaskContext = new();
                joinableTaskContext.Factory.Run(async () =>
                {
                    await Dispatcher.UIThread.InvokeAsync(CaptureParityPlanCoreAsync);
                });
            });
        }
        finally
        {
            GitExtensions.Shims.WinForms.ShimHost.IconExtractor = originalIconExtractor;
            iconProvider.ResetCache();
            accessor.ApplicationDataPath = originalApplicationDataPath;
            userSettingsSnapshot.AssertUnchanged(userSettingsPath);
            TestDirectory.Delete(settingsDirectory);
        }
    }

    private static async Task CaptureParityPlanCoreAsync()
    {
        AvaloniaSynchronizationContext.InstallIfNeeded();
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        GitExtensions.Shims.WinForms.ShimHost.MessageBoxHost = new StubMessageBoxHost();
        GitExtensions.Shims.WinForms.ShimHost.Clipboard = new CaptureClipboard();

        CapturePlan plan = CapturePlan.Load(GetCapturePlanPath());
        string? viewFilter = Environment.GetEnvironmentVariable(CaptureViewEnvironmentVariable);
        IReadOnlyList<CaptureComponentPlan> components = string.IsNullOrWhiteSpace(viewFilter)
            ? plan.Components
            : plan.Components
                .Where(component => component.TypeName.Contains(viewFilter, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        components.Should().NotBeEmpty($"{CaptureViewEnvironmentVariable} should match at least one capture-plan component");
        string? themeFilter = Environment.GetEnvironmentVariable(CaptureThemeEnvironmentVariable);
        IReadOnlyList<CaptureThemePlan> themes = string.IsNullOrWhiteSpace(themeFilter)
            ? plan.Themes
            : plan.Themes.Where(theme => theme.Id.Equals(themeFilter, StringComparison.OrdinalIgnoreCase)).ToArray();
        themes.Should().NotBeEmpty($"{CaptureThemeEnvironmentVariable} should match one capture-plan theme");
        string? scaleFilter = Environment.GetEnvironmentVariable(CaptureScaleEnvironmentVariable);
        IReadOnlyList<int> scales = string.IsNullOrWhiteSpace(scaleFilter)
            ? plan.Scales
            : plan.Scales.Where(scale => scale.ToString(System.Globalization.CultureInfo.InvariantCulture) == scaleFilter).ToArray();
        scales.Should().NotBeEmpty($"{CaptureScaleEnvironmentVariable} should match one capture-plan scale");

        Dictionary<string, ViewDescriptor> descriptors = GetViewDescriptors()
            .ToDictionary(descriptor => descriptor.ClassName, StringComparer.Ordinal);
        foreach (CaptureComponentPlan component in components)
        {
            descriptors.Should().ContainKey(component.TypeName);
        }

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(CaptureRepositoryEnvironmentVariable))
            && components.Any(component => typeof(Window).IsAssignableFrom(descriptors[component.TypeName].ViewType)))
        {
            throw new InvalidOperationException(
                $"Set {CaptureRepositoryEnvironmentVariable} to the representative repository from eng/avalonia/build-representative-repository.py before capturing windows.");
        }

        string outputDirectory = PrepareCaptureOutputDirectory();
        List<CaptureManifestEntry> entries = [];
        using CaptureContext context = new();
        string repositoryRoot = FindRepositoryRoot(Path.Combine(AppContext.BaseDirectory, "GitUI.Avalonia.Tests.dll"));
        IsPathContained(context.WorkingDirectory, repositoryRoot).Should().BeFalse(
            "capture repositories must be throwaway directories outside the working tree");
        CaptureSettingsProfile profile = LoadCaptureSettingsProfile(plan);
        CaptureSettingsSnapshot settingsSnapshot = CaptureSettingsSnapshot.Take(profile);
        try
        {
            ApplyCaptureProfile(profile);
            foreach (CaptureThemePlan theme in themes)
            {
                ApplyCaptureTheme(theme);
                foreach (int scalePercent in scales)
                {
                    foreach (CaptureComponentPlan component in components)
                    {
                        ViewDescriptor descriptor = descriptors[component.TypeName];
                        foreach (CaptureStatePlan state in component.States)
                        {
                            entries.Add(await CapturePlannedStateAsync(
                                context,
                                descriptor,
                                component,
                                theme,
                                scalePercent,
                                state,
                                plan.FixtureNowUtc,
                                outputDirectory));
                        }
                    }
                }
            }
        }
        finally
        {
            settingsSnapshot.Restore();
        }

        CaptureSetManifest manifest = new()
        {
            SchemaVersion = CaptureDocument.CurrentSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            FixtureNowUtc = plan.FixtureNowUtc,
            ToolVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0",
            Repository = context.WorkingDirectory,
            Captures = entries
        };
        string manifestPath = Path.Combine(outputDirectory, "manifest.json");
        File.WriteAllText(manifestPath, SerializeManifest(manifest));

        int expectedCount = components.Sum(component => component.States.Count) * themes.Count * scales.Count;
        entries.Should().HaveCount(expectedCount);
        entries.Should().NotContain(entry => entry.Status == CaptureStateStatus.Failed);
        entries.Where(entry => entry.Status == CaptureStateStatus.Captured).Should().OnlyContain(
            entry => File.Exists(Path.Combine(outputDirectory, entry.ImageFile!))
                     && File.Exists(Path.Combine(outputDirectory, entry.TreeFile!)));
        await TestContext.Progress.WriteLineAsync(
            $"Captured {entries.Count(entry => entry.Status == CaptureStateStatus.Captured)} Avalonia states "
            + $"and recorded {entries.Count(entry => entry.Status == CaptureStateStatus.Unsupported)} unsupported states in {outputDirectory}");
    }

    private static async Task<CaptureManifestEntry> CapturePlannedStateAsync(
        CaptureContext context,
        ViewDescriptor descriptor,
        CaptureComponentPlan component,
        CaptureThemePlan theme,
        int scalePercent,
        CaptureStatePlan state,
        DateTime? fixtureNowUtc,
        string outputRoot)
    {
        // parity-scaffolding: A factory-attempt bracket does not intercept the constructor's private clock.
        CaptureConstructionClockSample beforeFactory = SampleConstructionClock();
        Control view;
        try
        {
            view = CreateView(context, descriptor.ViewType, state);
        }
        catch (Exception exception)
        {
            CaptureConstructionClockSample afterAttempt = SampleConstructionClock();
            CaptureConstructionObservation failedConstructionObservation = CaptureConstructionClock.Create(
                beforeFactory, afterAttempt, [], []);
            if (exception is AvaloniaCaptureStateUnsupportedException)
            {
                return Unsupported(component.TypeName, theme.Id, scalePercent, state.Id, exception.Message)
                    with { ConstructionObservation = failedConstructionObservation };
            }

            return new CaptureManifestEntry
            {
                ComponentType = component.TypeName,
                ThemeId = theme.Id,
                ScalePercent = scalePercent,
                State = state.Id,
                Status = CaptureStateStatus.Failed,
                Note = exception.ToString(),
                DpiMode = CaptureDpiMode.HeadlessRenderScale,
                CaptureMethod = CaptureMethod.Unsupported,
                ConstructionObservation = failedConstructionObservation,
                ImageFile = null,
                TreeFile = null,
            };
        }

        CaptureConstructionClockSample afterFactory = SampleConstructionClock();
        IReadOnlyList<CaptureConstructionDateColumn> afterFactoryDateColumns = ReadConstructionDateColumns(view);
        CaptureConstructionObservation constructionObservation = CaptureConstructionClock.Create(
            beforeFactory, afterFactory, afterFactoryDateColumns, []);
        Control captureHost = view;
        bool cropToComponent = false;
        bool captureSourceClient = view is Dashboard;
        (double width, double height) = GetPlannedCaptureHostSize(captureHost.GetType(), scalePercent);
        if (descriptor.ViewType == typeof(WatermarkComboBox)
            || descriptor.ViewType == typeof(CaseSensitiveComboBox))
        {
            // parity-scaffolding: Code-only WinForms ComboBoxes receive this standalone capture size directly.
            view.Width = width;
            view.Height = height;
        }

        double renderScale = scalePercent / 100d;
        if (descriptor.ViewType == typeof(FileStatusList)
            || descriptor.ViewType == typeof(RevisionGridControl)
            || descriptor.ViewType == typeof(BlameViewerSettingsPage))
        {
            // parity-scaffolding: The WinForms standalone host keeps this Designer-sized control in physical pixels.
            width = (width - 0.75) / renderScale;
            height = (height - 0.75) / renderScale;
        }

        bool isWindow = captureHost is Window;
        Window window = captureHost as Window
            ?? new Window
            {
                Title = descriptor.ClassName,
                Content = captureHost,
            };
        window.Width = width;
        window.Height = height;
        window.SizeToContent = SizeToContent.Manual;
        window.RequestedThemeVariant = Application.Current?.RequestedThemeVariant;
        bool requiresExtendedPopupViewport = descriptor.ViewType == typeof(RevisionGridControl)
            && state.Kind == CaptureStateKind.MenuOpen
            && state.TargetField == "viewToolStripMenuItem";
        if (requiresExtendedPopupViewport)
        {
            // parity-scaffolding: Size the headless screen before Show; its overlay cannot grow
            // after realization, while the real desktop submenu is taller than the component.
            view.Width = width;
            view.Height = height;
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.VerticalAlignment = VerticalAlignment.Top;
            window.Width = 1200;
            window.Height = 900;
        }

        try
        {
            // Install the declared input before preparation or Show can settle the first
            // queued revision header. Keep acquisition inside the window-close lifetime.
            using CaptureFixtureClock fixtureClock = CaptureFixtureClock.Apply(
                new[] { view }.Concat(view.GetLogicalDescendants().OfType<Control>()), fixtureNowUtc);
            await PrepareViewAsync(captureHost, context);
            window.Show();
            // parity-scaffolding: The real application activates FormBrowse before its async
            // revision load settles. Activate the isolated window at the same lifecycle point;
            // activating after selecting HEAD lets Avalonia establish a new first-row anchor.
            window.Activate();
            Dispatcher.UIThread.RunJobs();
            // parity-scaffolding: A form may restore its persisted bounds during OnOpened;
            // the paired plan's declared size remains authoritative for every state.
            window.Width = requiresExtendedPopupViewport ? 1200 : width;
            window.Height = requiresExtendedPopupViewport ? 900 : height;
            window.SetRenderScaling(renderScale);
            if (!isWindow)
            {
                await SeedStandaloneControlAsync(captureHost, context);
            }

            if (cropToComponent)
            {
                await SeedStandaloneControlAsync(view, context);
            }

            ApplyTextValues(view, component);

            await WaitForAsyncViewsAsync(captureHost, context, state);
            PrepareRepositoryHostCaptureState(captureHost, state);
            foreach (ChecklistSettingsPage checklist in new[] { captureHost }
                         .Concat(captureHost.GetLogicalDescendants().OfType<Control>())
                         .OfType<ChecklistSettingsPage>())
            {
                SeedChecklist(checklist);
            }

            // parity-scaffolding: Async loaders may replace seeded text; the capture plan remains authoritative.
            ApplyTextValues(view, component);
            if (view is RevisionGridControl revisionGrid)
            {
                using (AvaloniaControlStateDriver.Apply(
                           view,
                           new CaptureStatePlan
                           {
                               Id = "revision-grid.initial-focus",
                               Kind = CaptureStateKind.Focus,
                               TargetField = "_gridView",
                           }))
                {
                }

                // parity-scaffolding: Both capture frameworks must drive menus and row states from HEAD, not the row used to establish focus.
                revisionGrid.SetSelectedRevision(context.HeadRevision.ObjectId).Should().BeTrue();
            }

            Dispatcher.UIThread.RunJobs();
            if (view is FileStatusList fileStatusList)
            {
                if (OperatingSystem.IsWindows())
                {
                    string vswhere = $@"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}\Microsoft Visual Studio\Installer\vswhere.exe";
                    if (File.Exists(vswhere))
                    {
                        // parity-scaffolding: Settle the original asynchronous Visual Studio discovery before the first menu state.
                        VisualStudioIntegration.Init();
                        for (int attempt = 0; attempt < 200 && !VisualStudioIntegration.IsVisualStudioInstalled; attempt++)
                        {
                            await Task.Delay(10);
                        }

                        VisualStudioIntegration.IsVisualStudioInstalled.Should().BeTrue();
                    }
                }

                // parity-scaffolding: Apply the real opening contract after the paired selection has settled.
                fileStatusList.UpdateContextMenu().Should().BeFalse();
            }

            Control? defaultFocusedControl = GetStandaloneDefaultFocusedControl(view);
            if (defaultFocusedControl is not null)
            {
                // parity-scaffolding: The WinForms standalone host gives its first focusable child
                // keyboard focus before applying non-focus states; establish the same baseline.
                defaultFocusedControl.Focus();
                Dispatcher.UIThread.RunJobs();
            }

            using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(view, state);
            if (view is FormBrowse capturedBrowse)
            {
                // The headless ListBox can establish its first-row anchor while queued layout
                // work is drained for the requested state. Reassert the paired HEAD boundary
                // after that drain, just as the WinForms capture worker does before rendering.
                await SelectAndWaitForFormBrowseRevisionAsync(capturedBrowse, context.HeadRevision);
                // A plan that starts on a lower tab can reach HEAD before the initial
                // selection event. Apply the same product GPG-tab update that event uses so
                // capture order does not decide whether the tab exists.
                bool shouldShowGpgInfo = AppSettings.ShowGpgInformation.Value && !context.HeadRevision.IsArtificial;
                if (capturedBrowse.GpgInfoTabPage.IsVisible != shouldShowGpgInfo)
                {
                    capturedBrowse.RefreshGpgInfo(context.HeadRevision);
                }

                capturedBrowse.GpgInfoTabPage.IsVisible.Should().Be(shouldShowGpgInfo);
                if (capturedBrowse.CommitInfoTabControl.SelectedItem == capturedBrowse.DiffTabPage)
                {
                    // Selecting the lower Diff tab starts its file-list and patch loaders.
                    // Capture the rendered patch only after both product surfaces settle.
                    Stopwatch diffStopwatch = Stopwatch.StartNew();
                    while ((capturedBrowse.revisionDiff.FileStatusList.AllItemsCount == 0
                            || string.IsNullOrEmpty(capturedBrowse.revisionDiff.FileViewer.TextEditor.Text))
                           && diffStopwatch.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        Dispatcher.UIThread.RunJobs();
                        await Task.Delay(10);
                    }

                    capturedBrowse.revisionDiff.FileStatusList.AllItemsCount.Should().BeGreaterThan(0);
                    capturedBrowse.revisionDiff.FileViewer.TextEditor.Text.Should().NotBeNullOrEmpty(
                        $"Diff selected file={capturedBrowse.revisionDiff.FileStatusList.SelectedItem?.Item.Name}, "
                        + $"displayed revision={capturedBrowse.revisionDiff.DisplayedRevision?.ObjectId}, "
                        + $"selected revision={capturedBrowse.RevisionGrid.SelectedRevision?.ObjectId}, "
                        + $"items={capturedBrowse.revisionDiff.FileStatusList.AllItemsCount}, "
                        + $"viewer mode={capturedBrowse.revisionDiff.FileViewer.GetAvaloniaTestAccessor().ViewMode}, "
                        + $"preview link={capturedBrowse.revisionDiff.FileViewer.GetAvaloniaTestAccessor().ShowPreviewLink.IsVisible}, "
                        + $"first id={capturedBrowse.revisionDiff.FileStatusList.SelectedFileStatusItem?.FirstRevision?.ObjectId}, "
                        + $"second id={capturedBrowse.revisionDiff.FileStatusList.SelectedFileStatusItem?.SecondRevision.ObjectId}");
                }

                if (capturedBrowse.CommitInfoTabControl.SelectedItem == capturedBrowse.TreeTabPage)
                {
                    // The file-tree selection starts a separate asynchronous blob preview.
                    // Compare the populated source preview, not an intermediate empty editor.
                    Stopwatch treeStopwatch = Stopwatch.StartNew();
                    while ((capturedBrowse.fileTree.FileStatusList.AllItemsCount == 0
                            || string.IsNullOrEmpty(capturedBrowse.fileTree.FileViewer.TextEditor.Text))
                           && treeStopwatch.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        Dispatcher.UIThread.RunJobs();
                        await Task.Delay(10);
                    }

                    capturedBrowse.fileTree.FileStatusList.AllItemsCount.Should().BeGreaterThan(0);
                    capturedBrowse.fileTree.FileViewer.TextEditor.Text.Should().NotBeNullOrEmpty(
                        $"Tree selected file={capturedBrowse.fileTree.FileStatusList.SelectedItem?.Item.Name}, "
                        + $"displayed revision={capturedBrowse.fileTree.DisplayedRevision?.ObjectId}, "
                        + $"selected revision={capturedBrowse.RevisionGrid.SelectedRevision?.ObjectId}, "
                        + $"items={capturedBrowse.fileTree.FileStatusList.AllItemsCount}");
                }

                // A lower-pane loader can drain selection work after publishing its first
                // content. Require the same stable HEAD boundary immediately before focus
                // and rendering so a later branch-tip selection cannot leak into one theme.
                await SelectAndWaitForFormBrowseRevisionAsync(capturedBrowse, context.HeadRevision);

                // Selecting and awaiting HEAD above can publish a final revision-selection event
                // that restores focus to the grid. WinForms receives the requested capture focus
                // after its equivalent load settles, so reassert the same product focus route at
                // this boundary rather than recording an intermediate grid-focused state.
                if (state.Kind == CaptureStateKind.Focus)
                {
                    switch (state.Id)
                    {
                        case "diff-files.focused":
                            capturedBrowse.revisionDiff.FileStatusList.Focus();
                            break;
                        case "file-tree.focused":
                            capturedBrowse.fileTree.FileStatusList.Focus();
                            break;
                        case "diff-text.focused":
                            capturedBrowse.revisionDiff.FileViewer.FocusViewer();
                            break;
                    }

                    Dispatcher.UIThread.RunJobs();
                }

                if ((state.Kind == CaptureStateKind.Focus && state.TargetField == "RevisionGrid")
                    || state.Kind == CaptureStateKind.MenuOpen)
                {
                    capturedBrowse.GetLogicalDescendants().OfType<Control>()
                        .First(control => control.Name == "_gridView")
                        .Focus();
                    Dispatcher.UIThread.RunJobs();
                }

                if (state.Kind == CaptureStateKind.MenuOpen
                    && state.TargetField == "commandsToolStripMenuItem")
                {
                    MethodInfo openingHandler = typeof(FormBrowse).GetMethod(
                        "CommandsToolStripMenuItem_DropDownOpening",
                        BindingFlags.Instance | BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("FormBrowse commands-menu opening handler was not found.");
                    openingHandler.Invoke(
                        capturedBrowse,
                        [capturedBrowse.commandsToolStripMenuItem, EventArgs.Empty]);
                }
            }

            // Activation and state routing can append diagnostics or complete an editor load;
            // the plan's deterministic text remains authoritative at the capture boundary.
            ApplyTextValues(view, component);
            Dispatcher.UIThread.RunJobs();
            Control[] popupSurfaceRoots = driver.PopupSurfaceRoots.ToArray();
            PixelRect[] actualPopupSurfaceBounds = popupSurfaceRoots
                .Select(popupRoot => GetScreenBounds(
                    popupRoot,
                    TopLevel.GetTopLevel(popupRoot) ?? window,
                    renderScale))
                .ToArray();
            // Headless overlay hosts clamp popup coordinates to the owner. Capture the real
            // unobscured primary and popup pixels separately, then compose them at the state
            // driver's requested screen bounds without scaling either bitmap.
            bool separateOverlaySurfaces = ReferenceEquals(view, window) && popupSurfaceRoots.Length > 0;
            constructionObservation = CaptureConstructionClock.Create(
                beforeFactory, afterFactory, afterFactoryDateColumns, ReadConstructionDateColumns(view));
            using WriteableBitmap primaryFrame = separateOverlaySurfaces
                ? CaptureWithoutOverlaySurfaces(window, popupSurfaceRoots)
                : CaptureRenderedFrame(window);
            using WriteableBitmap? overlayFrame = separateOverlaySurfaces
                ? CaptureRenderedFrame(window)
                : null;
            PixelRect primarySurfaceBounds = cropToComponent
                ? GetScreenBounds(view, window, renderScale)
                : ReferenceEquals(view, window)
                    ? GetScreenBounds(window, primaryFrame.PixelSize)
                    : GetScreenBounds(view, window, renderScale);
            List<WriteableBitmap> externalFrames = [];
            List<CapturedTopLevelFrame> capturedFrames =
            [
                new CapturedTopLevelFrame(
                    view,
                    primaryFrame,
                    GetScreenBounds(window, primaryFrame.PixelSize))
            ];
            List<WriteableBitmap> overlayFrames = [];
            try
            {
                foreach (TopLevel externalTopLevel in driver.ExternalTopLevels)
                {
                    WriteableBitmap externalFrame = CaptureRenderedFrame(
                        externalTopLevel,
                        "Headless Skia did not render an opened popup top level.");
                    externalFrames.Add(externalFrame);
                    capturedFrames.Add(new CapturedTopLevelFrame(
                        externalTopLevel,
                        externalFrame,
                        GetScreenBounds(externalTopLevel, externalFrame.PixelSize)));
                }

                PixelRect[] popupSurfaceBounds = popupSurfaceRoots
                    .Select((popupRoot, index) => driver.GetCaptureBounds(
                        popupRoot,
                        actualPopupSurfaceBounds[index]))
                    .ToArray();
                List<CapturedTopLevelFrame> compositingFrames = [.. capturedFrames];
                if (overlayFrame is not null)
                {
                    for (int index = 0; index < popupSurfaceRoots.Length; index++)
                    {
                        WriteableBitmap popupFrame = CropToScreenBounds(
                            overlayFrame,
                            window,
                            actualPopupSurfaceBounds[index]);
                        overlayFrames.Add(popupFrame);
                        compositingFrames.Add(new CapturedTopLevelFrame(
                            popupSurfaceRoots[index],
                            popupFrame,
                            popupSurfaceBounds[index]));
                    }
                }

                PixelRect imageBounds = popupSurfaceBounds.Length > 0 && !separateOverlaySurfaces
                    ? UnionBounds([primarySurfaceBounds, .. popupSurfaceBounds])
                    : (cropToComponent || captureSourceClient) && capturedFrames.Count == 1
                        ? primarySurfaceBounds
                        : UnionBounds(compositingFrames.Select(frame => frame.ScreenBounds));
                CaptureMethod captureMethod = compositingFrames.Count == 1
                    ? CaptureMethod.HeadlessSkia
                    : CaptureMethod.HeadlessSkiaComposite;
                using RenderTargetBitmap? composite = compositingFrames.Count == 1
                    ? null
                    : ComposeTopLevels(compositingFrames, imageBounds, renderScale);
                using WriteableBitmap? componentCrop = captureSourceClient
                    ? CropToScreenBounds(primaryFrame, window, primarySurfaceBounds)
                    : cropToComponent
                                                         && capturedFrames.Count == 1
                                                         && popupSurfaceBounds.Length == 0
                    ? CropToComponent(primaryFrame, view, window, imageBounds.Size, renderScale)
                    : null;
                using WriteableBitmap? overlayCrop = popupSurfaceBounds.Length > 0
                                                          && capturedFrames.Count == 1
                                                          && !separateOverlaySurfaces
                    ? CropToScreenBounds(primaryFrame, window, imageBounds)
                    : null;
                if (componentCrop is not null)
                {
                    EnsureRenderedContent(
                        componentCrop,
                        "The owning consumer rendered a blank component region.");
                }

                Bitmap image = composite is not null
                    ? composite
                    : componentCrop is not null
                        ? componentCrop
                        : overlayCrop is not null
                            ? overlayCrop
                        : primaryFrame;

                string relativeDirectory = Path.Combine(
                    Sanitize(component.TypeName),
                    Sanitize(theme.Id),
                    scalePercent.ToString(System.Globalization.CultureInfo.InvariantCulture));
                string absoluteDirectory = Path.Combine(outputRoot, relativeDirectory);
                Directory.CreateDirectory(absoluteDirectory);
                string imagePath = Path.Combine(absoluteDirectory, $"{Sanitize(state.Id)}.png");
                string treePath = Path.Combine(absoluteDirectory, $"{Sanitize(state.Id)}.tree.json");
                using (FileStream stream = File.Create(imagePath))
                {
                    image.Save(stream, PngBitmapEncoderOptions.Default);
                }

                AvaloniaControlTreeReader reader = new(view, renderScale, primarySurfaceBounds.Position, driver.PopupFocusOwner);
                List<CaptureSurface> surfaces = capturedFrames
                    .Select((capturedFrame, index) => reader.ReadSurface(
                        capturedFrame.TreeRoot,
                        index == 0 ? "primary" : $"popup:{index - 1}",
                        index == 0 ? primarySurfaceBounds : capturedFrame.ScreenBounds))
                    .ToList();
                surfaces.AddRange(driver.PopupSurfaceRoots.Select((popupRoot, index) => reader.ReadSurface(
                    popupRoot,
                    $"popup:{capturedFrames.Count - 1 + index}",
                    popupSurfaceBounds[index])));
                CaptureDocument document = CreateDocument(
                    view,
                    surfaces,
                    imageBounds.Size,
                    captureMethod,
                    theme,
                    GetThemeSourceSha256(theme),
                    scalePercent,
                    state.Id,
                    component.TypeName);
                string treeJson = CaptureJson.Serialize(document);
                CaptureJson.Serialize(CaptureJson.Deserialize(treeJson)).Should().Be(treeJson);
                File.WriteAllText(treePath, treeJson);

                return new CaptureManifestEntry
                {
                    ComponentType = component.TypeName,
                    ThemeId = theme.Id,
                    ScalePercent = scalePercent,
                    State = state.Id,
                    Status = CaptureStateStatus.Captured,
                    Note = null,
                    DpiMode = CaptureDpiMode.HeadlessRenderScale,
                    CaptureMethod = captureMethod,
                    ConstructionObservation = constructionObservation,
                    ImageFile = Path.GetRelativePath(outputRoot, imagePath).Replace('\\', '/'),
                    TreeFile = Path.GetRelativePath(outputRoot, treePath).Replace('\\', '/')
                };
            }
            finally
            {
                foreach (WriteableBitmap externalFrame in externalFrames)
                {
                    externalFrame.Dispose();
                }

                foreach (WriteableBitmap overlaySurfaceFrame in overlayFrames)
                {
                    overlaySurfaceFrame.Dispose();
                }
            }
        }
        catch (AvaloniaCaptureStateUnsupportedException exception)
        {
            return Unsupported(component.TypeName, theme.Id, scalePercent, state.Id, exception.Message)
                with { ConstructionObservation = constructionObservation };
        }
        catch (Exception exception)
        {
            return new CaptureManifestEntry
            {
                ComponentType = component.TypeName,
                ThemeId = theme.Id,
                ScalePercent = scalePercent,
                State = state.Id,
                Status = CaptureStateStatus.Failed,
                Note = exception.ToString(),
                DpiMode = CaptureDpiMode.HeadlessRenderScale,
                CaptureMethod = CaptureMethod.Unsupported,
                ConstructionObservation = constructionObservation,
                ImageFile = null,
                TreeFile = null
            };
        }
        finally
        {
            ReleaseRepositoryHostCaptureFixture(view);
            await DrainRepositoryHostCaptureAsync(view);
            window.Close();
            if (!ReferenceEquals(window, captureHost) && captureHost is IDisposable disposableHost)
            {
                disposableHost.Dispose();
            }

            Dispatcher.UIThread.RunJobs();
        }
    }

    internal static CaptureConstructionClockSample SampleConstructionClock()
    {
        // parity-scaffolding: Retain configured source inputs without replacing any production clock or font.
        WinFormsFont font = AppSettings.Font;
        return CaptureConstructionClock.Sample(new CaptureConstructionFont
        {
            Family = font.Name,
            SizePoints = font.Size,
            Bold = font.Bold,
            Italic = font.Italic,
            Underline = font.Style.HasFlag(GitExtensions.Shims.WinForms.FontStyle.Underline),
            Strikeout = font.Style.HasFlag(GitExtensions.Shims.WinForms.FontStyle.Strikeout),
        }, AppSettings.RelativeDate);
    }

    internal static IReadOnlyList<CaptureConstructionDateColumn> ReadConstructionDateColumns(Control root)
        // parity-scaffolding: Observe capture-owned actual widths without converting or reassigning them.
        => new[] { root }.Concat(root.GetLogicalDescendants().OfType<Control>())
            .OfType<RevisionGridControl>()
            .SelectMany(grid => grid.ColumnProviders.OfType<PortableDateColumnProvider>().Select(provider =>
            {
                if (!provider.Column.Width.IsAbsolute)
                {
                    throw new InvalidOperationException("The captured Date column must retain an absolute source width.");
                }

                double renderScale = TopLevel.GetTopLevel(grid)?.RenderScaling ?? 1;
                int dpi = checked((int)Math.Round(96 * renderScale, MidpointRounding.AwayFromZero));
                return new CaptureConstructionDateColumn
                {
                    Owner = ReferenceEquals(root, grid)
                        ? "$"
                        : !string.IsNullOrWhiteSpace(grid.Name) ? grid.Name : grid.GetType().FullName ?? grid.GetType().Name,
                    Provider = provider.GetType().FullName ?? provider.GetType().Name,
                    ColumnIndex = provider.Index,
                    Width = provider.Column.Width.Value,
                    Unit = CaptureConstructionWidthUnit.DeviceIndependentPixel,
                    Dpi = new CaptureDpi { X = dpi, Y = dpi },
                    RenderScale = renderScale,
                };
            })).ToArray();

    internal static async Task<CaptureSetManifest> CaptureConstructionProbeAsync(
        CaptureStatePlan state, DateTime fixtureNowUtc, string outputRoot, Type? viewType = null)
    {
        // parity-scaffolding: Exercise the actual capture consumer without opening the all-view matrix.
        using CaptureContext context = new();
        ViewDescriptor descriptor = viewType is null
            ? GetViewDescriptors().Single(view => view.ViewType == typeof(RevisionGridControl))
            : new ViewDescriptor("ConstructionProbe.axaml", "ConstructionProbe", viewType.FullName!, viewType);
        CaptureComponentPlan component = new() { TypeName = descriptor.ClassName, States = [state] };
        CaptureThemePlan theme = new() { Id = "light", Kind = "builtin", File = "invariant.css", IsBuiltin = true };
        CaptureManifestEntry entry = await CapturePlannedStateAsync(
            context, descriptor, component, theme, scalePercent: 100, state, fixtureNowUtc, outputRoot);
        CaptureSetManifest manifest = new()
        {
            SchemaVersion = CaptureDocument.CurrentSchemaVersion,
            CreatedAtUtc = DateTime.UtcNow,
            FixtureNowUtc = fixtureNowUtc,
            ToolVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0",
            Repository = context.WorkingDirectory,
            Captures = [entry],
        };
        Directory.CreateDirectory(outputRoot);
        File.WriteAllText(Path.Combine(outputRoot, "manifest.json"), SerializeManifest(manifest));
        return manifest;
    }

    private static Control? GetStandaloneDefaultFocusedControl(Control view)
        => view switch
        {
            EditNetSpell editNetSpell => editNetSpell.GetSpellTestAccessor().TextBox,
            BlameViewerSettingsPage => view.FindControl<Control>("cbIgnoreWhitespace"),
            CommitDialogSettingsPage => view.FindControl<Control>("chkAutocomplete"),
            FormBrowseRepoSettingsPage => view.FindControl<Control>("cboTerminal"),
            ShellExtensionSettingsPage => view.FindControl<Control>("cbAlwaysShowAllCommands"),
            FormChooseTranslation => view.FindControl<ListBox>("lvTranslations")?
                .GetLogicalDescendants().OfType<ListBoxItem>().FirstOrDefault(),
            FormCommitTemplateSettings form => form.FindControl<Button>("buttonOk")!,
            FormResetAnotherBranch form => form.GetTestAccessor().Branches,
            _ => null,
        };

    private static (double Width, double Height) GetPlannedCaptureHostSize(Type viewType, int scalePercent)
    {
        (double width, double height) = GetCaptureSize(viewType);
        if (viewType != typeof(EditNetSpell))
        {
            return (width, height);
        }

        double renderScale = scalePercent / 100d;
        double targetPixelWidth = Math.Floor(width * renderScale);
        double targetPixelHeight = Math.Floor(height * renderScale);
        return (
            (targetPixelWidth - 0.75) / renderScale,
            (targetPixelHeight - 0.75) / renderScale);
    }

    private static CaptureDocument CreateDocument(
        Control root,
        CaptureSurface surface,
        PixelSize imageSize,
        CaptureThemePlan theme,
        string sourceSha256,
        int scalePercent,
        string state,
        string? componentType = null)
        => CreateDocument(
            root,
            [surface],
            imageSize,
            CaptureMethod.HeadlessSkia,
            theme,
            sourceSha256,
            scalePercent,
            state,
            componentType);

    private static CaptureDocument CreateDocument(
        Control root,
        IReadOnlyList<CaptureSurface> surfaces,
        PixelSize imageSize,
        CaptureMethod captureMethod,
        CaptureThemePlan theme,
        string sourceSha256,
        int scalePercent,
        string state,
        string? componentType = null)
    {
        int dpi = checked(scalePercent * 96 / 100);
        return new CaptureDocument
        {
            SchemaVersion = CaptureDocument.CurrentSchemaVersion,
            Component = new CaptureComponent
            {
                TypeName = componentType ?? root.GetType().FullName ?? root.GetType().Name,
                AssemblyName = root.GetType().Assembly.GetName().Name ?? "GitUI.Avalonia"
            },
            Capture = new CaptureMetadata
            {
                Framework = "avalonia",
                Theme = new CaptureTheme
                {
                    Id = theme.Id,
                    Kind = theme.Kind,
                    SourceSha256 = sourceSha256
                },
                ScalePercent = scalePercent,
                Dpi = new CaptureDpi { X = dpi, Y = dpi },
                DpiMode = CaptureDpiMode.HeadlessRenderScale,
                State = state,
                StateStatus = CaptureStateStatus.Captured,
                StateNote = null
            },
            Image = new CaptureImage
            {
                WidthPx = imageSize.Width,
                HeightPx = imageSize.Height,
                CaptureMethod = captureMethod
            },
            Surfaces = surfaces
        };
    }

    private static PixelRect GetScreenBounds(TopLevel topLevel, PixelSize frameSize)
    {
        PixelPoint origin = topLevel.PointToScreen(default);
        return new PixelRect(origin.X, origin.Y, frameSize.Width, frameSize.Height);
    }

    private static PixelRect GetScreenBounds(Control control, TopLevel topLevel, double renderScale)
    {
        Point relativeOrigin = control.TranslatePoint(default, topLevel)
            ?? throw new AvaloniaCaptureStateUnsupportedException("The popup host could not be translated into owning-window coordinates.");
        PixelPoint topLevelOrigin = topLevel.PointToScreen(default);
        return new PixelRect(
            checked(topLevelOrigin.X + ToPixel(relativeOrigin.X, renderScale)),
            checked(topLevelOrigin.Y + ToPixel(relativeOrigin.Y, renderScale)),
            Math.Max(1, ToPixel(AvaloniaControlTreeReader.GetSourceClientSize(control).Width, renderScale)),
            Math.Max(1, ToPixel(AvaloniaControlTreeReader.GetSourceClientSize(control).Height, renderScale)));

        static int ToPixel(double value, double scale) =>
            checked((int)Math.Round(value * scale, MidpointRounding.AwayFromZero));
    }

    private static PixelRect UnionBounds(IEnumerable<PixelRect> bounds)
    {
        PixelRect[] values = bounds.ToArray();
        if (values.Length == 0)
        {
            throw new AvaloniaCaptureStateUnsupportedException("No rendered top-level surfaces were available for capture.");
        }

        int left = values.Min(value => value.X);
        int top = values.Min(value => value.Y);
        int right = values.Max(value => value.Right);
        int bottom = values.Max(value => value.Bottom);
        return new PixelRect(left, top, checked(right - left), checked(bottom - top));
    }

    // parity-scaffolding: Exact-height combo boxes are cropped from a real owning consumer,
    // preserving the product template and layout instead of enlarging the standalone control.
    private static WriteableBitmap CropToComponent(
        WriteableBitmap source,
        Control component,
        TopLevel topLevel,
        PixelSize targetSize,
        double renderScale)
    {
        Point relativeOrigin = component.TranslatePoint(default, topLevel)
            ?? throw new AvaloniaCaptureStateUnsupportedException("The component could not be translated into owning-window coordinates.");
        int sourceX = checked((int)Math.Round(relativeOrigin.X * renderScale, MidpointRounding.AwayFromZero));
        int sourceY = checked((int)Math.Round(relativeOrigin.Y * renderScale, MidpointRounding.AwayFromZero));
        if (sourceX < 0
            || sourceY < 0
            || sourceX + targetSize.Width > source.PixelSize.Width
            || sourceY + targetSize.Height > source.PixelSize.Height)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The owning consumer did not contain the requested component crop.");
        }

        using WriteableBitmap normalizedSource = new(
            source.PixelSize,
            source.Dpi,
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using (ILockedFramebuffer normalizedFramebuffer = normalizedSource.Lock())
        {
            source.CopyPixels(normalizedFramebuffer);
        }

        WriteableBitmap crop = new(targetSize, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer sourceFramebuffer = normalizedSource.Lock();
        using ILockedFramebuffer targetFramebuffer = crop.Lock();
        byte[] row = new byte[targetSize.Width * 4];
        for (int y = 0; y < targetSize.Height; y++)
        {
            Marshal.Copy(
                IntPtr.Add(sourceFramebuffer.Address, ((sourceY + y) * sourceFramebuffer.RowBytes) + (sourceX * 4)),
                row,
                0,
                row.Length);
            Marshal.Copy(row, 0, IntPtr.Add(targetFramebuffer.Address, y * targetFramebuffer.RowBytes), row.Length);
        }

        return crop;
    }

    private static WriteableBitmap CropToScreenBounds(
        WriteableBitmap source,
        TopLevel topLevel,
        PixelRect targetBounds)
    {
        PixelPoint sourceOrigin = topLevel.PointToScreen(default);
        int sourceX = targetBounds.X - sourceOrigin.X;
        int sourceY = targetBounds.Y - sourceOrigin.Y;
        if (sourceX < 0
            || sourceY < 0
            || sourceX + targetBounds.Width > source.PixelSize.Width
            || sourceY + targetBounds.Height > source.PixelSize.Height)
        {
            throw new AvaloniaCaptureStateUnsupportedException("The real overlay popup exceeds the enlarged capture viewport.");
        }

        using WriteableBitmap normalizedSource = new(
            source.PixelSize,
            source.Dpi,
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using (ILockedFramebuffer normalizedFramebuffer = normalizedSource.Lock())
        {
            source.CopyPixels(normalizedFramebuffer);
        }

        WriteableBitmap crop = new(targetBounds.Size, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using ILockedFramebuffer sourceFramebuffer = normalizedSource.Lock();
        using ILockedFramebuffer targetFramebuffer = crop.Lock();
        byte[] row = new byte[targetBounds.Width * 4];
        for (int y = 0; y < targetBounds.Height; y++)
        {
            Marshal.Copy(
                IntPtr.Add(sourceFramebuffer.Address, ((sourceY + y) * sourceFramebuffer.RowBytes) + (sourceX * 4)),
                row,
                0,
                row.Length);
            Marshal.Copy(row, 0, IntPtr.Add(targetFramebuffer.Address, y * targetFramebuffer.RowBytes), row.Length);
        }

        return crop;
    }

    // parity-scaffolding: Headless Skia renders each real Avalonia top level independently;
    // preserve their reported screen placement when producing the one image shared with ParityDiff.
    private static RenderTargetBitmap ComposeTopLevels(
        IReadOnlyList<CapturedTopLevelFrame> frames,
        PixelRect imageBounds,
        double renderScale)
    {
        RenderTargetBitmap composite = new(
            imageBounds.Size,
            new Vector(96 * renderScale, 96 * renderScale));
        using DrawingContext context = composite.CreateDrawingContext();
        foreach (CapturedTopLevelFrame frame in frames)
        {
            Rect destination = new(
                (frame.ScreenBounds.X - imageBounds.X) / renderScale,
                (frame.ScreenBounds.Y - imageBounds.Y) / renderScale,
                frame.Frame.PixelSize.Width / renderScale,
                frame.Frame.PixelSize.Height / renderScale);
            context.DrawImage(frame.Frame, new Rect(frame.Frame.Size), destination);
        }

        return composite;
    }

    private sealed record CapturedTopLevelFrame(
        Control TreeRoot,
        WriteableBitmap Frame,
        PixelRect ScreenBounds);

    private static void ApplyTextValues(Control root, CaptureComponentPlan component)
    {
        foreach ((string fieldName, string text) in component.TextValues)
        {
            Control? target = FindRootFieldControl(root, fieldName) ?? FindNamedControl(root, fieldName);
            if (target is null)
            {
                throw new InvalidDataException($"Text seed field '{fieldName}' was not found on {component.TypeName}.");
            }

            switch (target)
            {
                // parity-scaffolding: Seeds editable Avalonia combo boxes from the shared capture plan.
                case ComboBox comboBox when comboBox.IsEditable:
                    comboBox.Text = text;
                    comboBox.IsDropDownOpen = false;
                    break;
                // parity-scaffolding: Preserve the composite editor's visual tree while seeding
                // its product text boundary; assigning Content would replace its native TextBox.
                case EditNetSpell editNetSpell:
                    editNetSpell.Text = text;
                    break;
                case TextBox textBox:
                    textBox.Text = text;
                    break;
                // parity-scaffolding: Seeds read-only Avalonia text surfaces from the shared capture plan.
                case TextBlock textBlock:
                    textBlock.Text = text;
                    break;
                case ContentControl contentControl:
                    contentControl.Content = text;
                    break;

                // parity-scaffolding: Seeds native AvaloniaEdit surfaces from the shared capture plan.
                case TextEditor textEditor:
                    textEditor.Text = text;
                    break;
                default:
                    throw new InvalidDataException($"Text seed field '{fieldName}' does not expose a supported text boundary.");
            }
        }
    }

    private static Control? FindRootFieldControl(Control root, string fieldName)
    {
        for (Type? type = root.GetType(); type is not null; type = type.BaseType)
        {
            FieldInfo? field = type.GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field?.GetValue(root) is Control control)
            {
                return control;
            }
        }

        return null;
    }

    private static Control? FindNamedControl(Control root, string fieldName)
    {
        if (root.Name == fieldName)
        {
            return root;
        }

        foreach (Control child in root.GetLogicalChildren().OfType<Control>())
        {
            if (FindNamedControl(child, fieldName) is Control match)
            {
                return match;
            }
        }

        return null;
    }

    private static IEnumerable<CaptureNode> Flatten(CaptureNode root)
    {
        yield return root;
        foreach (CaptureNode child in root.Children)
        {
            foreach (CaptureNode descendant in Flatten(child))
            {
                yield return descendant;
            }
        }
    }

    private static CaptureManifestEntry Unsupported(
        string componentType,
        string themeId,
        int scalePercent,
        string state,
        string note) =>
        new()
        {
            ComponentType = componentType,
            ThemeId = themeId,
            ScalePercent = scalePercent,
            State = state,
            Status = CaptureStateStatus.Unsupported,
            Note = note,
            DpiMode = null,
            CaptureMethod = CaptureMethod.Unsupported,
            ImageFile = null,
            TreeFile = null
        };

    private static string SerializeManifest(CaptureSetManifest manifest)
    {
        JsonSerializerOptions options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return JsonSerializer.Serialize(manifest, options) + Environment.NewLine;
    }

    private static void EnsureRenderedContent(
        WriteableBitmap bitmap,
        string unsupportedMessage = "Headless Skia returned a blank image.")
    {
        if (HasRenderedContent(bitmap))
        {
            return;
        }

        throw new AvaloniaCaptureStateUnsupportedException(unsupportedMessage);
    }

    private static WriteableBitmap CaptureRenderedFrame(
        TopLevel topLevel,
        string unsupportedMessage = "Headless Skia returned a blank image.")
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            WriteableBitmap? frame = topLevel.CaptureRenderedFrame();
            if (frame is not null && HasRenderedContent(frame))
            {
                return frame;
            }

            frame?.Dispose();
            topLevel.InvalidateVisual();
        }

        throw new AvaloniaCaptureStateUnsupportedException(unsupportedMessage);
    }

    private static WriteableBitmap CaptureWithoutOverlaySurfaces(
        TopLevel topLevel,
        IReadOnlyList<Control> popupSurfaceRoots)
    {
        bool[] originalVisibility = popupSurfaceRoots.Select(control => control.IsVisible).ToArray();
        try
        {
            foreach (Control popupSurfaceRoot in popupSurfaceRoots)
            {
                popupSurfaceRoot.IsVisible = false;
            }

            Dispatcher.UIThread.RunJobs();
            return CaptureRenderedFrame(
                topLevel,
                "Headless Skia did not render the popup owner's unobscured primary surface.");
        }
        finally
        {
            for (int index = 0; index < popupSurfaceRoots.Count; index++)
            {
                popupSurfaceRoots[index].IsVisible = originalVisibility[index];
            }

            Dispatcher.UIThread.RunJobs();
        }
    }

    private static bool HasRenderedContent(WriteableBitmap bitmap)
    {
        using ILockedFramebuffer framebuffer = bitmap.Lock();
        int bytesPerPixel = framebuffer.Format.BitsPerPixel / 8;
        int firstPixel = Marshal.ReadInt32(framebuffer.Address);
        int stepX = Math.Max(1, framebuffer.Size.Width / 64);
        int stepY = Math.Max(1, framebuffer.Size.Height / 64);
        for (int y = 0; y < framebuffer.Size.Height; y += stepY)
        {
            for (int x = 0; x < framebuffer.Size.Width; x += stepX)
            {
                IntPtr address = IntPtr.Add(framebuffer.Address, (y * framebuffer.RowBytes) + (x * bytesPerPixel));
                if (Marshal.ReadInt32(address) != firstPixel)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string GetCapturePlanPath()
    {
        string? configuredPath = Environment.GetEnvironmentVariable(CapturePlanEnvironmentVariable);
        return string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(
                FindRepositoryRoot(Path.Combine(AppContext.BaseDirectory, "GitUI.Avalonia.Tests.dll")),
                "eng",
                "avalonia",
                "p0.2-capture-plan.json")
            : Path.GetFullPath(configuredPath);
    }

    private static CaptureSettingsProfile LoadCaptureSettingsProfile(CapturePlan plan)
    {
        string path = Path.Combine(AppContext.BaseDirectory, plan.SettingsProfile);
        CaptureSettingsProfile? profile = JsonSerializer.Deserialize<CaptureSettingsProfile>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return profile ?? throw new InvalidDataException("The capture settings profile is empty.");
    }

    private static void ApplyCaptureProfile(CaptureSettingsProfile profile)
    {
        AppSettings.Font = new WinFormsFont(profile.UiFontFamily, profile.UiFontSizePoints);
        AppSettings.FixedWidthFont = new WinFormsFont(profile.FixedFontFamily, profile.FixedFontSizePoints);
        AppSettings.CommitFont = new WinFormsFont(profile.UiFontFamily, profile.UiFontSizePoints);
        AppSettings.MonospaceFont = new WinFormsFont(profile.FixedFontFamily, profile.FixedFontSizePoints);
        AppSettings.Dictionary = "en-US";
        AppSettings.MarkIllFormedLinesInCommitMsg.Value = true;
        AppSettings.TelemetryEnabled.Value = false;
        AppSettings.CheckForUpdates.Value = false;
        AppSettings.ShowAvailableDiffTools.Value = false;
        AppSettings.ShowConEmuTab.Value = false;
        AppSettings.Translation.Value = "English";
        AppSettings.CurrentTranslation = "English";
        foreach ((string key, string value) in profile.AppSettings)
        {
            AppSettings.SetString(key, value);
        }

        AvaloniaFontSettings.ApplyAppSettings();
    }

    private static void ApplyCaptureTheme(CaptureThemePlan theme)
    {
        AppSettings.ThemeId = new ThemeId(theme.Id, theme.IsBuiltin);
        AppSettings.ThemeVariations = [];
        AppSettings.UseSystemVisualStyle.Value = theme.Id.Equals("light", StringComparison.OrdinalIgnoreCase);
        AvaloniaThemeSettings.ApplyAppSettings();
    }

    private static string GetThemeSourceSha256(CaptureThemePlan theme)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Themes", theme.File);
        IsPathContained(path, AppContext.BaseDirectory).Should().BeTrue(
            "capture themes must come from the isolated test runtime, not the user themes directory");
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static bool IsPathContained(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(fullRoot, comparison);
    }

    private static string Sanitize(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(character => invalid.Contains(character) || character is '.' ? '_' : character).ToArray());
    }

    private sealed class DuplicateNameTextHost : Grid
    {
        private readonly TextBox _textEditor = new() { Name = "_textEditor", Text = "Owner text before seed" };

        public DuplicateNameTextHost()
        {
            NestedEditor = new TextBox { Name = "_textEditor", Text = "Nested text" };
            Children.Add(new Border { Child = NestedEditor });
            Children.Add(_textEditor);
        }

        public TextBox OwnerEditor => _textEditor;

        public TextBox NestedEditor { get; }
    }

    private sealed class ContextMenuCaptureHost : UserControl
    {
        private readonly ContextMenu _mainContextMenu;

        public ContextMenuCaptureHost()
        {
            _mainContextMenu = new ContextMenu
            {
                ItemsSource = Enumerable.Range(1, 6)
                    .Select(index => new MenuItem { Header = $"Command {index}" })
                    .ToArray()
            };
            _mainContextMenu.Opening += (_, _) => OpeningCount++;
            Content = new Button
            {
                Content = "Owner",
                ContextMenu = _mainContextMenu
            };
        }

        public int OpeningCount { get; private set; }

        public ContextMenu Menu => _mainContextMenu;
    }

    private sealed record CaptureSettingsProfile
    {
        public required string UiFontFamily { get; init; }

        public required float UiFontSizePoints { get; init; }

        public required string FixedFontFamily { get; init; }

        public required float FixedFontSizePoints { get; init; }

        public required IReadOnlyDictionary<string, string> AppSettings { get; init; }
    }

    private sealed record CaptureSettingsSnapshot(
        WinFormsFont Font,
        WinFormsFont FixedWidthFont,
        WinFormsFont CommitFont,
        WinFormsFont MonospaceFont,
        ThemeId ThemeId,
        string[] ThemeVariations,
        bool UseSystemVisualStyle,
        string Dictionary,
        bool MarkIllFormedLines,
        bool? TelemetryEnabled,
        bool CheckForUpdates,
        bool ShowAvailableDiffTools,
        IReadOnlyDictionary<string, string?> ProfileSettings)
    {
        public static CaptureSettingsSnapshot Take(CaptureSettingsProfile profile)
        {
            return new CaptureSettingsSnapshot(
                AppSettings.Font,
                AppSettings.FixedWidthFont,
                AppSettings.CommitFont,
                AppSettings.MonospaceFont,
                AppSettings.ThemeId,
                AppSettings.ThemeVariations,
                AppSettings.UseSystemVisualStyle,
                AppSettings.Dictionary,
                AppSettings.MarkIllFormedLinesInCommitMsg,
                AppSettings.TelemetryEnabled,
                AppSettings.CheckForUpdates,
                AppSettings.ShowAvailableDiffTools,
                profile.AppSettings.Keys.ToDictionary(
                    key => key,
                    key => AppSettings.GetString(key, defaultValue: null),
                    StringComparer.Ordinal));
        }

        public void Restore()
        {
            AppSettings.Font = Font;
            AppSettings.FixedWidthFont = FixedWidthFont;
            AppSettings.CommitFont = CommitFont;
            AppSettings.MonospaceFont = MonospaceFont;
            AppSettings.ThemeId = ThemeId;
            AppSettings.ThemeVariations = ThemeVariations;
            AppSettings.UseSystemVisualStyle.Value = UseSystemVisualStyle;
            AppSettings.Dictionary = Dictionary;
            AppSettings.MarkIllFormedLinesInCommitMsg.Value = MarkIllFormedLines;
            AppSettings.TelemetryEnabled.Value = TelemetryEnabled;
            AppSettings.CheckForUpdates.Value = CheckForUpdates;
            AppSettings.ShowAvailableDiffTools.Value = ShowAvailableDiffTools;
            foreach ((string key, string? value) in ProfileSettings)
            {
                AppSettings.SetString(key, value ?? string.Empty);
            }

            AvaloniaFontSettings.ApplyAppSettings();
            AvaloniaThemeSettings.ApplyAppSettings();
        }
    }

    private sealed record SettingsFileSnapshot(bool Exists, byte[] Content)
    {
        public static SettingsFileSnapshot Take(string path) =>
            File.Exists(path)
                ? new SettingsFileSnapshot(Exists: true, File.ReadAllBytes(path))
                : new SettingsFileSnapshot(Exists: false, []);

        public void AssertUnchanged(string path)
        {
            File.Exists(path).Should().Be(Exists, "capture must not create or remove the real settings file");
            if (Exists)
            {
                File.ReadAllBytes(path).Should().Equal(Content, "capture must not modify the real settings file");
            }
        }
    }
}
