using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.ParityCapture;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.Compat;
using GitUI.HelperDialogs;
using GitUIPluginInterfaces;
using NSubstitute;
using WinFormsInputParityToAvalonia;
using WinFormsKeys = GitExtensions.Shims.WinForms.Keys;

namespace GitExtensionsTests;

[TestFixture]
[Category("P1_5")]
public sealed class InputAccessibilityTests
{
    [Test]
    public void Generated_input_metadata_should_match_the_WinForms_Designers()
    {
        string repositoryRoot = FindRepositoryRoot();
        string generatedPath = Path.Combine(
            repositoryRoot,
            "src",
            "app",
            "GitUI.Avalonia",
            "Compat",
            "WinFormsInputMetadata.g.cs");

        File.ReadAllText(generatedPath).ReplaceLineEndings("\n").Should().Be(InputMetadataGenerator.Generate(
        [
            (
                Path.Combine(repositoryRoot, "src", "app", "GitUI"),
                Path.Combine(repositoryRoot, "src", "app", "GitUI.Avalonia")),
            (
                Path.Combine(repositoryRoot, "src", "plugins", "Gource"),
                Path.Combine(repositoryRoot, "src", "plugins", "Gource")),
            (
                Path.Combine(repositoryRoot, "src", "plugins", "CreateLocalBranches"),
                Path.Combine(repositoryRoot, "src", "plugins", "CreateLocalBranches")),
        ]));
        WinFormsInputMetadata.ByType.Should().HaveCount(144);
        WinFormsInputMetadata.ByType.Values.Sum(controls => controls.Count).Should().Be(1562);
        WinFormsInputMetadata.ByType["GitUI.CommandsDialogs.FormSettings"]
            .Single(control => control.FieldName == "label10")
            .TabIndex.Should().Be(19);
        WinFormsInputMetadata.ByType["GitUI.ScriptsEngine.FormFilePrompt"]
            .Single(control => control.FieldName == "tableLayoutPanel1")
            .TabIndex.Should().Be(0);
        WinFormsInputMetadata.ByType["GitUI.UserControls.PasswordInput"]
            .Single(control => control.FieldName == "TableLayoutPanel")
            .TabIndex.Should().Be(1);
        WinFormsInputMetadata.ByType["GitUI.HelperDialogs.FormResetCurrentBranch"]
            .Single(control => control.FieldName == "gbResetType")
            .IsTabStop.Should().BeFalse();
        WinFormsInputMetadata.ByType["GitUI.CommandsDialogs.SettingsDialog.Pages.RevisionLinksSettingsPage"]
            .Select(control => control.FieldName).Should().Contain(["panel1", "tableLayoutPanel1", "tableLayoutPanel3"]);
        WinFormsInputMetadata.SourceByType.Should().ContainKey("GitUI.CommandsDialogs.FormBrowse");
        WinFormsInputMetadata.SourceByType["GitUI.CommandsDialogs.FormBrowse"]
            .Single(item => item.FieldName == "toolStripButtonPull")
            .SourceType.Should().Be("ToolStripSplitButton");
        WinFormsInputMetadata.SourceByType["GitUI.CommandsDialogs.RevisionDiffControl"]
            .Single(item => item.FieldName == "LeftSplitContainer")
            .SourceType.Should().Be("SplitContainer");
        IReadOnlyList<SourceControlMetadata> diffViewerFields =
            WinFormsInputMetadata.SourceByType["GitUI.CommandsDialogs.SettingsDialog.Pages.DiffViewerSettingsPage"];
        diffViewerFields.Single(item => item.FieldName == "MaxDiffFileSize").SourceType.Should().Be("NumericUpDown");
        diffViewerFields.Single(item => item.FieldName == "label2").SourceType.Should().Be("Label");
        WinFormsInputMetadata.AutoSizeRootTypes.Should().Contain("GitUI.CommandsDialogs.FormCompareToBranch");
        WinFormsInputMetadata.DesignerDpiByType["GitUI.CommandsDialogs.FormFormatPatch"]
            .Should().Be(new DesignerDpiMetadata(120, 120));
    }

    [Test]
    public void DesignerDpiByType_should_require_normalized_sizes_for_120_dpi_windows()
    {
        const double NormalDpi = 96;
        const int AuthoredDpi = 120;
        string root = FindRepositoryRoot();
        string originalRoot = Path.Combine(root, "src", "app", "GitUI");
        string twinRoot = Path.Combine(root, "src", "app", "GitUI.Avalonia");
        string pluginRoot = Path.Combine(root, "src", "plugins");
        string[] types = [.. WinFormsInputMetadata.DesignerDpiByType
            .Where(entry => entry.Value == new DesignerDpiMetadata(AuthoredDpi, AuthoredDpi))
            .Select(entry => entry.Key)];
        types.Should().HaveCount(9);

        foreach (string type in types)
        {
            string name = type[(type.LastIndexOf('.') + 1)..];
            bool plugin = type.StartsWith("GitExtensions.Plugins.", StringComparison.Ordinal);
            string sourceRoot = plugin ? pluginRoot : originalRoot;
            string designer = Directory.EnumerateFiles(sourceRoot, $"{name}.Designer.cs", SearchOption.AllDirectories).Single();
            string view = Path.ChangeExtension(Path.GetRelativePath(sourceRoot, designer), null);
            view = Path.ChangeExtension(view, ".axaml");
            XElement window = XDocument.Load(Path.Combine(plugin ? pluginRoot : twinRoot, view)).Root!;
            window.Name.LocalName.Should().Be("Window");

            Match client = Regex.Match(File.ReadAllText(designer),
                @"(?m)^[ \t]*(?:this\.)?ClientSize = new Size\((\d+), (\d+)\);", RegexOptions.CultureInvariant);
            client.Success.Should().BeTrue(type);
            double width = double.Parse(client.Groups[1].Value, CultureInfo.InvariantCulture) * NormalDpi / AuthoredDpi;
            double height = double.Parse(client.Groups[2].Value, CultureInfo.InvariantCulture) * NormalDpi / AuthoredDpi;
            ((double)window.Attribute("Width")!).Should().BeApproximately(width, 2, type);

            // The original compact Add Files window is constrained by its native minimum.
            double expectedHeight = type == typeof(FormAddFiles).FullName ? 65 : height;
            ((double)window.Attribute("Height")!).Should().BeApproximately(expectedHeight, 1, type);
        }
    }

    [Test]
    public void Generated_dashboard_metadata_should_include_named_native_layout_and_menu_fields()
    {
        const string DashboardType = "GitUI.CommandsDialogs.BrowseDialog.DashboardControl.Dashboard";
        const string RepositoryListType = "GitUI.CommandsDialogs.BrowseDialog.DashboardControl.UserRepositoriesList";
        WinFormsInputMetadata.SourceByType[DashboardType]
            .Single(item => item.FieldName == "tableLayoutPanel1").SourceType.Should().Be("TableLayoutPanel");
        foreach (string name in new[] { "tableLayoutPanel1", "tableLayoutPanel2" })
        {
            WinFormsInputMetadata.SourceByType[RepositoryListType]
                .Single(item => item.FieldName == name).SourceType.Should().Be("TableLayoutPanel");
        }

        WinFormsInputMetadata.SourceByType[RepositoryListType]
            .Single(item => item.FieldName == "menuStripRecentMenu").SourceType.Should().Be("MenuStrip");
        WinFormsInputMetadata.SourceByType[RepositoryListType]
            .Single(item => item.FieldName == "mnuTop").SourceType.Should().Be("ToolStripMenuItem");
        DesignerLayoutMetadata header = WinFormsInputMetadata.LayoutByType[RepositoryListType]
            .Single(item => item.FieldName == "tableLayoutPanel1");
        header.Dock.Should().Be("Bottom");
        header.AutoSize.Should().BeTrue();
        header.Margin.Should().Be(new Thickness(2));
    }

    [Test]
    public void Generated_layout_metadata_should_preserve_repository_host_and_embedded_editor_semantics()
    {
        IReadOnlyList<DesignerLayoutMetadata> create = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.RepoHosting.CreatePullRequestForm"];
        IReadOnlyList<DesignerLayoutMetadata> editor = WinFormsInputMetadata.LayoutByType[
            "GitUI.SpellChecker.EditNetSpell"];

        DesignerLayoutMetadata body = create.Single(item => item.FieldName == "_bodyTB");
        body.Anchor.Should().Equal("Top", "Bottom", "Left", "Right");
        body.Margin.Should().Be(new Thickness(3, 4, 3, 4));

        DesignerLayoutMetadata textBox = editor.Single(item => item.FieldName == "TextBox");
        textBox.Dock.Should().Be("Fill");
        textBox.Margin.Should().Be(new Thickness(0));
        textBox.BorderStyle.Should().Be("None");

        IReadOnlyList<DesignerLayoutMetadata> remotes = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.FormRemotes"];
        remotes.Single(item => item.FieldName == "panel1").Padding.Should().Be(new Thickness(8));
        remotes.Single(item => item.FieldName == "pnlManagementContainer").Padding.Should().Be(new Thickness(8, 4, 8, 8));
        remotes.Single(item => item.FieldName == "pnlMgtDetails").Dock.Should().Be("Top");

        IReadOnlyList<DesignerLayoutMetadata> commit = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.SettingsDialog.Pages.CommitDialogSettingsPage"];
        commit.Single(item => item.FieldName == "lblCommitDialogNumberOfPreviousMessages")
            .Anchor.Should().Equal("Left");
        WinFormsInputMetadata.SourceByType[
                "GitUI.CommandsDialogs.SettingsDialog.Pages.CommitDialogSettingsPage"]
            .Single(item => item.FieldName == "_NO_TRANSLATE_CommitDialogNumberOfPreviousMessages")
            .SourceType.Should().Be("NumericUpDown");

        IReadOnlyList<DesignerLayoutMetadata> about = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.FormAbout"];
        about.Single(item => item.FieldName == "label2").Anchor.Should().Equal("Top", "Left", "Right");

        WinFormsInputMetadata.LayoutByType[
                "GitUI.CommandsDialogs.SettingsDialog.Pages.ShellExtensionSettingsPage"]
            .Single(item => item.FieldName == "menuHelp")
            .AutoSize.Should().BeTrue();

        IReadOnlyList<DesignerLayoutMetadata> formatPatch = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.FormFormatPatch"];
        formatPatch.Single(item => item.FieldName == "Browse").Margin.Should().Be(new Thickness(3));
        formatPatch.Single(item => item.FieldName == "lblPatches").Padding.Should().Be(new Thickness(0, 5, 0, 0));

        IReadOnlyList<DesignerLayoutMetadata> stash = WinFormsInputMetadata.LayoutByType[
            "GitUI.CommandsDialogs.FormStash"];
        stash.Single(item => item.FieldName == "StashKeepIndex").Margin.Should().Be(new Thickness(3));
        stash.Single(item => item.FieldName == "toolStrip1").Padding.Should().Be(new Thickness(2));

        DesignerLayoutMetadata branchChanges = WinFormsInputMetadata.LayoutByType[
                "GitUI.UserControls.BranchSelector"]
            .Single(item => item.FieldName == "lbChanges");
        branchChanges.HasExplicitForeground.Should().BeTrue();
        branchChanges.HasExplicitBackground.Should().BeFalse();
    }

    [AvaloniaTest]
    public void Capture_state_size_should_resize_and_restore_the_client_surface()
    {
        Window window = new() { Width = 240, Height = 140 };
        window.Show();
        try
        {
            CaptureStatePlan state = new()
            {
                Id = "resized",
                Kind = CaptureStateKind.Normal,
                WidthDip = 340,
                HeightDip = 220
            };

            using (AvaloniaControlStateDriver.Apply(window, state))
            {
                window.Bounds.Size.Should().Be(new Size(340, 220));
            }

            window.Bounds.Size.Should().Be(new Size(240, 140));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Original_tab_order_and_TabStop_should_be_applied_to_same_named_controls()
    {
        FormClone clone = new();
        FormCommit commit = new();

        KeyboardNavigation.GetTabIndex(clone.FindControl<ComboBox>("_NO_TRANSLATE_From")!).Should().Be(1);
        KeyboardNavigation.GetTabIndex(clone.FindControl<Button>("FromBrowse")!).Should().Be(2);
        KeyboardNavigation.GetTabIndex(clone.FindControl<ComboBox>("_NO_TRANSLATE_To")!).Should().Be(4);
        KeyboardNavigation.GetTabIndex(commit.FindControl<Button>("Commit")!).Should().Be(101);
        KeyboardNavigation.GetTabIndex(commit.FindControl<CheckBox>("Amend")!).Should().Be(104);
        KeyboardNavigation.GetIsTabStop(commit.FindControl<GitUI.Editor.FileViewer>("SelectedDiff")!).Should().BeFalse();

        clone.Close();
        commit.Close();
    }

    [AvaloniaTest]
    public void Radio_button_TabStop_should_follow_the_checked_control_like_WinForms()
    {
        IGitModule module = Substitute.For<IGitModule>();
        module.GetRefs(Arg.Any<RefsFilter>()).Returns([]);
        IGitUICommands commands = Substitute.For<IGitUICommands>();
        commands.Module.Returns(module);
        FormCompareToBranch form = new(commands, default);
        SmallControlTestSupport.BranchSelectorAccessor accessor = form.GetTestAccessor().BranchSelector.GetTestAccessor();

        KeyboardNavigation.GetIsTabStop(accessor.LocalBranch).Should().BeFalse();
        KeyboardNavigation.GetIsTabStop(accessor.Remotebranch).Should().BeTrue();

        accessor.LocalBranch.IsChecked = true;

        KeyboardNavigation.GetIsTabStop(accessor.LocalBranch).Should().BeTrue();
        KeyboardNavigation.GetIsTabStop(accessor.Remotebranch).Should().BeFalse();
        form.Close();
    }

    [AvaloniaTest]
    public void Original_accessible_names_and_generated_automation_identifiers_should_be_applied()
    {
        GitConfigSettingsPage settings = new();
        Button browse = settings.FindControl<Button>("btnCommitTemplateBrowse")!;

        AutomationProperties.GetName(browse).Should().Be("Browse Path to commit template");
        AutomationProperties.GetAutomationId(browse).Should().Be("btnCommitTemplateBrowse");

        FormClone clone = new();
        Control[] actionable = clone.GetLogicalDescendants()
            .OfType<Control>()
            .Where(InputAccessibility.IsActionable)
            .ToArray();
        actionable.Should().NotBeEmpty();
        actionable.Should().OnlyContain(control => !string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)));

        ((IDisposable)settings).Dispose();
        clone.Close();
    }

    [AvaloniaTest]
    public void Generated_button_name_and_access_key_should_follow_the_caption()
    {
        CheckBox option = new() { Content = "_Push tag" };
        InputAccessibility.Apply(option);
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(option)!;
        peer.GetName().Should().Be("Push tag");
        AutomationProperties.GetAccessKey(option).Should().Be("Alt+P");

        option.Content = "Push _tag to 'release__mirror'";
        peer.GetName().Should().Be("Push tag to 'release_mirror'");
        AutomationProperties.GetAccessKey(option).Should().Be("Alt+T");

        option.Content = "Push to 'release__mirror'";
        peer.GetName().Should().Be("Push to 'release_mirror'");
        AutomationProperties.GetAccessKey(option).Should().BeNullOrEmpty();
    }

    [AvaloniaTest]
    [TestCase(true, "Explicit name")]
    [TestCase(false, "Explicit name")]
    [TestCase(false, "Push tag")]
    public void Generated_button_caption_should_yield_to_an_explicit_automation_name(bool before, string name)
    {
        CheckBox option = new() { Content = "_Push tag" };
        if (before)
        {
            AutomationProperties.SetName(option, name);
        }

        InputAccessibility.Apply(option);
        if (!before)
        {
            AutomationProperties.SetName(option, name);
        }

        option.Content = "Push tag to 'origin'";
        ControlAutomationPeer.CreatePeerForElement(option)!.GetName().Should().Be(name);
    }

    [AvaloniaTest]
    public void Generated_button_caption_should_preserve_external_labels_and_explicit_access_keys()
    {
        Button labeled = new() { Content = "Placeholder" };
        AutomationProperties.SetLabeledBy(labeled, new TextBlock { Text = "External label" });
        InputAccessibility.Apply(labeled);
        labeled.Content = "New caption";
        AutomationProperties.GetName(labeled).Should().Be("External label");

        Button action = new() { Content = "Placeholder" };
        AutomationProperties.SetAccessKey(action, "Alt+X");
        InputAccessibility.Apply(action);
        action.Content = "_Render";
        AutomationProperties.GetName(action).Should().Be("Render");
        AutomationProperties.GetAccessKey(action).Should().Be("Alt+X");

        Button fromToolTip = new();
        ToolTip.SetTip(fromToolTip, "Open repository");
        InputAccessibility.Apply(fromToolTip);
        fromToolTip.Content = "Recent";
        AutomationProperties.GetName(fromToolTip).Should().Be("Open repository");
    }

    [AvaloniaTest]
    public void Late_hyperlink_captions_should_keep_literal_underscores_and_tooltip_help()
    {
        HyperlinkButton link = new();
        ToolTip.SetTip(link, "Change author");
        InputAccessibility.Apply(link);
        AutomationPeer peer = ControlAutomationPeer.CreatePeerForElement(link)!;
        peer.GetName().Should().Be("Change author");

        link.Content = "Test_Author";
        peer.GetName().Should().Be("Test_Author");
        AutomationProperties.GetAccessKey(link).Should().BeNullOrEmpty();
        AutomationProperties.GetHelpText(link).Should().Be("Change author");

        AutomationProperties.SetName(link, "Explicit author");
        link.Content = "Other_Author";
        peer.GetName().Should().Be("Explicit author");
    }

    [AvaloniaTest]
    public void Branch_fields_should_expose_their_label_names_and_access_keys()
    {
        using FormPull form = new();
        TextBox local = form.FindControl<TextBox>("localBranch")!;
        ComboBox remote = form.FindControl<ComboBox>("Branches")!;
        local.IsEnabled = false;
        local.Text = "main";

        AutomationProperties.GetLabeledBy(local).Should().BeSameAs(form.FindControl<Label>("lblLocalBranch"));
        AutomationProperties.GetName(local).Should().Be("Local branch");
        AutomationProperties.GetAccessKey(local).Should().Be("Alt+L");
        AutomationProperties.GetAutomationId(local).Should().Be("localBranch");
        AutomationProperties.GetLabeledBy(remote).Should().BeSameAs(form.FindControl<Label>("lblRemoteBranch"));
        AutomationProperties.GetName(remote).Should().Be("Remote branch");
        AutomationProperties.GetAccessKey(remote).Should().Be("Alt+O");
        AutomationProperties.GetAutomationId(remote).Should().Be("Branches");

        using FormPush push = new();
        ComboBox source = push.FindControl<ComboBox>("_NO_TRANSLATE_Branch")!;
        AutomationProperties.GetName(source).Should().Be("Branch to push");
        AutomationProperties.GetAccessKey(source).Should().Be("Alt+B");
        AutomationProperties.GetName(push.FindControl<ComboBox>("RemoteBranch")!).Should().Be("to");

        using FormClone clone = new();
        ComboBox branch = clone.FindControl<ComboBox>("_NO_TRANSLATE_Branches")!;
        AutomationProperties.GetName(branch).Should().Be("Branch:");
        AutomationProperties.GetAccessKey(branch).Should().Be("Alt+A");
    }

    [AvaloniaTest]
    public void Focused_combo_edit_should_expose_its_translated_label_without_mnemonic_markers()
    {
        ComboBox combo = new()
        {
            Name = "_NO_TRANSLATE_Branches",
            IsEditable = true,
            ItemsSource = new[] { "first", "topic_name" },
            SelectedIndex = 1,
        };
        Label caption = new() { Content = "Br_anche__locale:", Target = combo };
        Window window = new()
        {
            Width = 300,
            Height = 100,
            Content = new StackPanel { Children = { caption, combo } },
        };
        InputAccessibility.Apply(window);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            TextBox edit = combo.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_EditableTextBox");
            edit.Focus(NavigationMethod.Tab).Should().BeTrue();
            ControlAutomationPeer.CreatePeerForElement(combo)!.GetName().Should().Be("Branche_locale:");
            ControlAutomationPeer.CreatePeerForElement(edit)!.GetName().Should().Be("Branche_locale:");
            AutomationProperties.GetAccessKey(combo).Should().Be("Alt+A");

            AutomationProperties.SetName(combo, "Explicit replacement");
            Dispatcher.UIThread.RunJobs();

            ControlAutomationPeer.CreatePeerForElement(edit)!.GetName().Should().Be("Explicit replacement");
            combo.SelectedIndex.Should().Be(1);
            combo.SelectedItem.Should().Be("topic_name");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Target_labels_should_preserve_explicit_accessibility_properties_and_unlabeled_fallbacks()
    {
        TextBox named = new();
        TextBox labeled = new();
        TextBlock explicitLabel = new() { Text = "Repository" };
        TextBox fallback = new() { Name = "txtBranchName" };
        AutomationProperties.SetName(named, "Explicit name");
        AutomationProperties.SetLabeledBy(labeled, explicitLabel);
        StackPanel panel = new()
        {
            Children =
            {
                new Label { Content = "_First", Target = named },
                named,
                new Label { Content = "_Second", Target = labeled },
                labeled,
                explicitLabel,
                fallback,
            },
        };

        InputAccessibility.Apply(panel);

        AutomationProperties.GetName(named).Should().Be("Explicit name");
        AutomationProperties.GetLabeledBy(labeled).Should().BeSameAs(explicitLabel);
        AutomationProperties.GetName(labeled).Should().Be("Repository");
        AutomationProperties.GetName(fallback).Should().Be("Branch Name");
    }

    [AvaloniaTest]
    public void Native_labels_should_route_mnemonics_to_the_original_input_targets()
    {
        FormClone form = new();
        Label repositoryLabel = form.FindControl<Label>("repositoryLabel")!;
        ComboBox source = form.FindControl<ComboBox>("_NO_TRANSLATE_From")!;

        repositoryLabel.Content.Should().Be("Repository to _clone:");
        repositoryLabel.Target.Should().BeSameAs(source);
        form.Close();

        ComboBox target = new() { ItemsSource = new[] { "one", "two" } };
        Label label = new() { Content = "_Choice:", Target = target };
        Button other = new() { Content = "Other" };
        StackPanel content = new();
        content.Children.Add(label);
        content.Children.Add(target);
        content.Children.Add(other);
        Window window = new() { Width = 240, Height = 140, Content = content };
        window.Show();
        try
        {
            other.Focus(NavigationMethod.Tab).Should().BeTrue();

            window.KeyPress(Key.C, RawInputModifiers.Alt, PhysicalKey.C, "c");
            Dispatcher.UIThread.RunJobs();

            target.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Multiline_radio_button_mnemonics_should_remain_native_AccessText()
    {
        FormResetCurrentBranch form = new();
        RadioButton keep = form.FindControl<RadioButton>("Keep")!;
        RadioButton merge = form.FindControl<RadioButton>("Merge")!;
        RadioButton hard = form.FindControl<RadioButton>("Hard")!;

        keep.Content.Should().BeOfType<AccessText>().Which.Text.Should().StartWith("_Keep:");
        merge.Content.Should().BeOfType<AccessText>().Which.Text.Should().StartWith("_Merge:");
        hard.Content.Should().BeOfType<AccessText>().Which.Text.Should().StartWith("_Hard:");

        form.Close();
    }

    [AvaloniaTest]
    public void Menu_mnemonics_should_always_show_access_key_underlines()
    {
        MenuItem topItem = new() { Header = "_Repository" };
        Menu menu = new() { ItemsSource = new[] { topItem } };
        Border contextOwner = new() { ContextMenu = new ContextMenu() };
        MenuItem contextItem = new() { Header = "_Open" };
        contextOwner.ContextMenu.ItemsSource = new[] { contextItem };
        StackPanel content = new();
        content.Children.Add(menu);
        content.Children.Add(contextOwner);
        Window window = new() { Width = 240, Height = 140, Content = content };
        InputAccessibility.Apply(window);

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            topItem.GetVisualDescendants()
                .OfType<AccessText>()
                .Single()
                .ShowAccessKey.Should().BeTrue();

            contextOwner.ContextMenu.Open(contextOwner);
            Dispatcher.UIThread.RunJobs();
            contextItem.GetVisualDescendants()
                .OfType<AccessText>()
                .Single()
                .ShowAccessKey.Should().BeTrue();
        }
        finally
        {
            contextOwner.ContextMenu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(Key.Apps, RawInputModifiers.None, false)]
    [TestCase(Key.F10, RawInputModifiers.Shift, false)]
    [TestCase(Key.Apps, RawInputModifiers.None, true)]
    [TestCase(Key.F10, RawInputModifiers.Shift, true)]
    public void Context_menu_keys_should_open_the_focused_controls_menu(Key key, RawInputModifiers modifiers, bool cancel)
    {
        ListBox list = new() { Name = "lstItems", ItemsSource = new[] { "one", "two" }, SelectedIndex = 0 };
        ContextMenu menu = new() { ItemsSource = new[] { new MenuItem { Header = "Action" } } };
        list.ContextMenu = menu;
        int openingCount = 0;
        menu.Opening += (_, e) =>
        {
            openingCount++;
            e.Cancel = cancel;
        };
        Window window = new() { Width = 240, Height = 120, Content = list };
        InputAccessibility.Apply(window);
        window.Show();
        try
        {
            ListBoxItem item = (ListBoxItem)list.ContainerFromIndex(0)!;
            item.Focus(NavigationMethod.Tab).Should().BeTrue();

            window.KeyPress(key, modifiers, key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10, keySymbol: null);
            Dispatcher.UIThread.RunJobs();
            openingCount.Should().Be(key == Key.F10 ? 1 : 0);
            menu.IsOpen.Should().Be(key == Key.F10 && !cancel);
            window.KeyRelease(key, modifiers, key == Key.Apps ? PhysicalKey.ContextMenu : PhysicalKey.F10, keySymbol: null);
            Dispatcher.UIThread.RunJobs();

            openingCount.Should().Be(1);
            menu.IsOpen.Should().Be(!cancel);
        }
        finally
        {
            menu.Close();
            window.Close();
        }
    }

    [AvaloniaTest]
    public void List_and_tree_arrow_keys_should_move_the_selection()
    {
        ListBox list = new() { ItemsSource = new[] { "one", "two", "three" }, SelectedIndex = 0 };
        TreeViewItem[] treeItems =
        [
            new TreeViewItem { Header = "one" },
            new TreeViewItem { Header = "two" },
            new TreeViewItem { Header = "three" },
        ];
        TreeView tree = new()
        {
            ItemsSource = treeItems,
            SelectedItem = treeItems[0],
        };
        Grid content = new() { RowDefinitions = new RowDefinitions("*,*") };
        content.Children.Add(list);
        Grid.SetRow(tree, 1);
        content.Children.Add(tree);
        Window window = new() { Width = 300, Height = 240, Content = content };
        window.Show();
        try
        {
            ListBoxItem listItem = (ListBoxItem)list.ContainerFromIndex(0)!;
            listItem.Focus(NavigationMethod.Tab).Should().BeTrue();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
            list.SelectedIndex.Should().Be(1);

            TreeViewItem treeItem = (TreeViewItem)tree.ContainerFromItem(treeItems[0])!;
            treeItem.Focus(NavigationMethod.Tab).Should().BeTrue();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, keySymbol: null);
            tree.SelectedItem.Should().BeSameAs(treeItems[1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(false, "GitExtensionsWindowTextBrush")]
    [TestCase(true, "GitExtensionsNativeButtonFocusCueBrush")]
    public void Keyboard_focus_should_use_the_WinForms_dotted_focus_adorner(bool nativeButton, string resourceKey)
    {
        foreach (ThemeVariant theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Button button = new()
            {
                Width = 100,
                Height = 30,
                Content = "Action",
            };
            if (nativeButton)
            {
                button.Classes.Add("gitextensions-dialog-action");
                button.Classes.Add("gitextensions-native-dialog-action");
            }

            Button other = new() { Content = "Other action" };
            Window window = new()
            {
                Width = 160,
                Height = 120,
                RequestedThemeVariant = theme,
                Content = new StackPanel { Children = { other, button } },
            };
            window.Show();
            try
            {
                button.Focus(NavigationMethod.Pointer).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();
                window.GetVisualDescendants().OfType<WinFormsFocusAdorner>().Should().BeEmpty();
                other.Focus(NavigationMethod.Pointer).Should().BeTrue();
                button.Focus(NavigationMethod.Tab).Should().BeTrue();
                Dispatcher.UIThread.RunJobs();

                WinFormsFocusAdorner adorner = window.GetVisualDescendants()
                    .OfType<WinFormsFocusAdorner>()
                    .Single();
                adorner.Bounds.Width.Should().Be(button.Bounds.Width);
                adorner.Bounds.Height.Should().Be(button.Bounds.Height);

                window.TryFindResource(resourceKey, theme, out object? expectedResource).Should().BeTrue();
                adorner.Stroke.Should().BeSameAs(expectedResource.Should().BeAssignableTo<IBrush>().Which);
                if (nativeButton)
                {
                    adorner.Stroke.Should().BeAssignableTo<ISolidColorBrush>().Which.Color.Should().Be(Colors.Black);
                }

                window.Resources[resourceKey] = Brushes.Orange;
                Dispatcher.UIThread.RunJobs();
                adorner.Stroke.Should().BeSameAs(Brushes.Orange);
            }
            finally
            {
                window.Close();
            }
        }
    }

    [AvaloniaTest]
    public void Capture_focus_should_delegate_from_a_semantic_container_to_its_focusable_item()
    {
        TabControl tabs = new()
        {
            ItemsSource = new[]
            {
                new TabItem { Header = "First", Content = "First content" },
                new TabItem { Header = "Second", Content = "Second content" },
            },
        };
        Window window = new() { Width = 260, Height = 140, Content = tabs };
        window.Show();
        try
        {
            CaptureStatePlan state = new() { Id = "focused", Kind = CaptureStateKind.Focus };

            using AvaloniaControlStateDriver driver = AvaloniaControlStateDriver.Apply(tabs, state);

            tabs.IsKeyboardFocusWithin.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void Persisted_Control_hotkeys_should_project_to_macOS_Meta()
    {
        KeyGesture gesture = KeysMapper.ToKeyGesture(WinFormsKeys.Control | WinFormsKeys.K, useMetaForControl: true)!;

        gesture.Key.Should().Be(Key.K);
        gesture.KeyModifiers.Should().Be(KeyModifiers.Meta);
    }

    private static string FindRepositoryRoot([CallerFilePath] string startPath = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(startPath)!);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "GitExtensions.Avalonia.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find the repository root from {startPath}.");
    }
}
