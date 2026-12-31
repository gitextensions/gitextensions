using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Extensibility.Translations;
using GitUI.CommandsDialogs;
using GitUI.CommandsDialogs.SettingsDialog;
using GitUI.CommandsDialogs.SettingsDialog.Pages;
using GitUI.UserControls.Settings;
using Microsoft.VisualStudio.Threading;
using NSubstitute;
using ResourceManager;

namespace GitExtensionsTests;

[TestFixture]
public sealed class DiffViewerSettingsPageTests
{
    [AvaloniaTest]
    public void FormSettings_should_register_diff_viewer_beneath_detailed_and_navigate_to_it()
    {
        GitUI.ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        FormSettings form = new();
        FormSettingsTestSupport.Accessor accessor = form.GetTestAccessor();
        accessor.InitializePages();
        DetailedSettingsPage detailed = accessor.SettingsTreeView.SettingsPages
            .OfType<DetailedSettingsPage>()
            .Single();
        DiffViewerSettingsPage diffViewer = accessor.SettingsTreeView.SettingsPages
            .OfType<DiffViewerSettingsPage>()
            .Single();

        TreeView tree = accessor.SettingsTreeView.FindControl<TreeView>("treeView1")
            ?? throw new InvalidOperationException("The settings tree was not created.");
        TreeViewItem detailedNode = tree.Items
            .OfType<TreeViewItem>()
            .SelectMany(node => node.Items.OfType<TreeViewItem>())
            .Single(node => node.Tag is DetailedSettingsPage);
        detailedNode.Tag.Should().BeSameAs(detailed);
        detailedNode.Items
            .OfType<TreeViewItem>()
            .Select(node => node.Tag)
            .OfType<DiffViewerSettingsPage>()
            .Should().ContainSingle().Which.Should().BeSameAs(diffViewer);

        form.GotoPage(DiffViewerSettingsPage.GetPageReference());

        SettingsPageHeader header = accessor.CurrentPage.Should().BeOfType<SettingsPageHeader>().Subject;
        header.GetTestAccessor().Page.Should().BeSameAs(diffViewer);
        diffViewer.GetTitle().Should().Be("Diff viewer");
    }

    [AvaloniaTest]
    [TestCase(false, 1.0)]
    [TestCase(true, 1.5)]
    public void Numeric_edits_should_keep_their_units_and_text_color_on_hover_and_focus(bool dark, double scale)
    {
        using DiffViewerSettingsPage page = new();
        Window window = new()
        {
            Content = page.GuiControl,
            Width = 890,
            Height = 655,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.SetRenderScaling(scale);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            NumericUpDown ruler = page.FindControl<NumericUpDown>("VerticalRulerPosition")!;
            NumericUpDown size = page.FindControl<NumericUpDown>("MaxDiffFileSize")!;
            (size.Bounds.Top - ruler.Bounds.Bottom).Should().BeApproximately(6, 1 / scale);
            size.Bounds.Bottom.Should().BeLessThanOrEqualTo(((Grid)size.Parent!).Bounds.Height);
            page.FindControl<Button>("btnSaveCurrentViewSettingsAsDefault")!.Focus().Should().BeTrue();
            CheckEdit(ruler, "label1");
            CheckEdit(size, "label2");
        }
        finally
        {
            window.Close();
        }

        void CheckEdit(NumericUpDown number, string labelName)
        {
            string? caption = page.FindControl<TextBlock>(labelName)!.Text;
            TextBox edit = number.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PART_TextBox");
            ControlAutomationPeer.CreatePeerForElement(number)!.GetName().Should().Be(caption);
            Color foreground = ((ISolidColorBrush)number.Foreground!).Color;
            window.MouseMove(edit.TranslatePoint(edit.Bounds.Center - edit.Bounds.Position, window)!.Value);
            Dispatcher.UIThread.RunJobs();
            edit.IsPointerOver.Should().BeTrue();
            edit.IsFocused.Should().BeFalse();
            ((ISolidColorBrush)edit.Foreground!).Color.Should().Be(foreground);
            edit.Focus(NavigationMethod.Tab).Should().BeTrue();
            ControlAutomationPeer.CreatePeerForElement(edit)!.GetName().Should().Be(caption);
            ((ISolidColorBrush)edit.Foreground!).Color.Should().Be(foreground);
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void MaxDiffFileSize_should_load_and_save_the_original_setting_with_its_label()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.MaxDiffFileSizeMb.Value = 23;
        DiffViewerSettingsPage page = new();
        page.LoadSettings();

        page.FindControl<TextBlock>("label2")!.Text.Should().Be("Max file size for diff view [MB]");
        NumericUpDown size = page.FindControl<NumericUpDown>("MaxDiffFileSize")!;
        size.Minimum.Should().Be(0);
        size.Maximum.Should().Be(100);
        size.Value.Should().Be(23);

        size.Value = 0;
        page.SaveSettings();
        AppSettings.MaxDiffFileSizeMb.Value.Should().Be(0);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Diff_viewer_settings_should_roundtrip_all_values()
    {
        bool originalRememberWhitespace = AppSettings.RememberIgnoreWhiteSpacePreference;
        bool originalOmitUninteresting = AppSettings.OmitUninterestingDiff;
        bool originalRememberEntireFile = AppSettings.RememberShowEntireFilePreference;
        bool originalRememberAppearance = AppSettings.RememberDiffDisplayAppearance.Value;
        bool originalRememberNonPrinting = AppSettings.RememberShowNonPrintingCharsPreference;
        bool originalRememberContext = AppSettings.RememberNumberOfContextLines;
        bool originalRememberSyntax = AppSettings.RememberShowSyntaxHighlightingInDiff;
        bool originalOpenSubmodule = AppSettings.OpenSubmoduleDiffInSeparateWindow;
        bool originalContinuousScroll = AppSettings.AutomaticContinuousScroll;
        bool originalShowAllParents = AppSettings.ShowDiffForAllParents;
        bool originalShowDiffTools = AppSettings.ShowAvailableDiffTools;
        int originalRuler = AppSettings.DiffVerticalRulerPosition;
        bool originalGitColoring = AppSettings.UseGitColoring.Value;
        bool originalReverseColoring = AppSettings.ReverseGitColoring.Value;
        try
        {
            AppSettings.RememberIgnoreWhiteSpacePreference.Value = true;
            AppSettings.OmitUninterestingDiff.Value = false;
            AppSettings.RememberShowEntireFilePreference.Value = true;
            AppSettings.RememberDiffDisplayAppearance.Value = false;
            AppSettings.RememberShowNonPrintingCharsPreference.Value = true;
            AppSettings.RememberNumberOfContextLines.Value = false;
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value = true;
            AppSettings.OpenSubmoduleDiffInSeparateWindow.Value = false;
            AppSettings.AutomaticContinuousScroll.Value = true;
            AppSettings.ShowDiffForAllParents.Value = false;
            AppSettings.ShowAvailableDiffTools.Value = true;
            AppSettings.DiffVerticalRulerPosition.Value = 91;
            AppSettings.UseGitColoring.Value = true;
            AppSettings.ReverseGitColoring.Value = false;

            DiffViewerSettingsPage page = new();
            page.LoadSettings();
            CheckBox rememberIgnoreWhitespace = page.FindControl<CheckBox>("chkRememberIgnoreWhiteSpacePreference")!;
            CheckBox omitUninterestingDiff = page.FindControl<CheckBox>("chkOmitUninterestingDiff")!;
            CheckBox rememberEntireFile = page.FindControl<CheckBox>("chkRememberShowEntireFilePreference")!;
            SettingsCheckBox rememberDiffAppearance = page.FindControl<SettingsCheckBox>("chkRememberDiffAppearancePreference")!;
            CheckBox rememberNonPrinting = page.FindControl<CheckBox>("chkRememberShowNonPrintingCharsPreference")!;
            CheckBox rememberContextLines = page.FindControl<CheckBox>("chkRememberNumberOfContextLines")!;
            CheckBox rememberSyntaxHighlighting = page.FindControl<CheckBox>("chkRememberShowSyntaxHighlightingInDiff")!;
            CheckBox openSubmoduleSeparately = page.FindControl<CheckBox>("chkOpenSubmoduleDiffInSeparateWindow")!;
            CheckBox automaticContinuousScroll = page.FindControl<CheckBox>("chkContScrollToNextFileOnlyWithAlt")!;
            SettingsCheckBox showAllParents = page.FindControl<SettingsCheckBox>("chkShowDiffForAllParents")!;
            SettingsCheckBox showAllDiffTools = page.FindControl<SettingsCheckBox>("chkShowAllCustomDiffTools")!;
            NumericUpDown verticalRulerPosition = page.FindControl<NumericUpDown>("VerticalRulerPosition")!;
            SettingsCheckBox useGitColoring = page.FindControl<SettingsCheckBox>("chkUseGitColoring")!;
            SettingsCheckBox reverseGitColoring = page.FindControl<SettingsCheckBox>("chkUseGEThemeGitColoring")!;
            rememberIgnoreWhitespace.IsChecked.Should().BeTrue();
            omitUninterestingDiff.IsChecked.Should().BeFalse();
            rememberEntireFile.IsChecked.Should().BeTrue();
            rememberDiffAppearance.Checked.Should().BeFalse();
            rememberNonPrinting.IsChecked.Should().BeTrue();
            rememberContextLines.IsChecked.Should().BeFalse();
            rememberSyntaxHighlighting.IsChecked.Should().BeTrue();
            openSubmoduleSeparately.IsChecked.Should().BeFalse();
            automaticContinuousScroll.IsChecked.Should().BeTrue();
            showAllParents.Checked.Should().BeFalse();
            showAllDiffTools.Checked.Should().BeTrue();
            verticalRulerPosition.Value.Should().Be(91);
            useGitColoring.Checked.Should().BeTrue();
            reverseGitColoring.Checked.Should().BeFalse();
            reverseGitColoring.IsEnabled.Should().BeTrue();

            rememberIgnoreWhitespace.IsChecked = false;
            omitUninterestingDiff.IsChecked = true;
            rememberEntireFile.IsChecked = false;
            rememberDiffAppearance.Checked = true;
            rememberNonPrinting.IsChecked = false;
            rememberContextLines.IsChecked = true;
            rememberSyntaxHighlighting.IsChecked = false;
            openSubmoduleSeparately.IsChecked = true;
            automaticContinuousScroll.IsChecked = false;
            showAllParents.Checked = true;
            showAllDiffTools.Checked = false;
            verticalRulerPosition.Value = 73;
            useGitColoring.Checked = false;
            reverseGitColoring.Checked = true;
            page.SaveSettings();

            AppSettings.RememberIgnoreWhiteSpacePreference.Value.Should().BeFalse();
            AppSettings.OmitUninterestingDiff.Value.Should().BeTrue();
            AppSettings.RememberShowEntireFilePreference.Value.Should().BeFalse();
            AppSettings.RememberDiffDisplayAppearance.Value.Should().BeTrue();
            AppSettings.RememberShowNonPrintingCharsPreference.Value.Should().BeFalse();
            AppSettings.RememberNumberOfContextLines.Value.Should().BeTrue();
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value.Should().BeFalse();
            AppSettings.OpenSubmoduleDiffInSeparateWindow.Value.Should().BeTrue();
            AppSettings.AutomaticContinuousScroll.Value.Should().BeFalse();
            AppSettings.ShowDiffForAllParents.Value.Should().BeTrue();
            AppSettings.ShowAvailableDiffTools.Value.Should().BeFalse();
            AppSettings.DiffVerticalRulerPosition.Value.Should().Be(73);
            AppSettings.UseGitColoring.Value.Should().BeFalse();
            AppSettings.ReverseGitColoring.Value.Should().BeTrue();
        }
        finally
        {
            AppSettings.RememberIgnoreWhiteSpacePreference.Value = originalRememberWhitespace;
            AppSettings.OmitUninterestingDiff.Value = originalOmitUninteresting;
            AppSettings.RememberShowEntireFilePreference.Value = originalRememberEntireFile;
            AppSettings.RememberDiffDisplayAppearance.Value = originalRememberAppearance;
            AppSettings.RememberShowNonPrintingCharsPreference.Value = originalRememberNonPrinting;
            AppSettings.RememberNumberOfContextLines.Value = originalRememberContext;
            AppSettings.RememberShowSyntaxHighlightingInDiff.Value = originalRememberSyntax;
            AppSettings.OpenSubmoduleDiffInSeparateWindow.Value = originalOpenSubmodule;
            AppSettings.AutomaticContinuousScroll.Value = originalContinuousScroll;
            AppSettings.ShowDiffForAllParents.Value = originalShowAllParents;
            AppSettings.ShowAvailableDiffTools.Value = originalShowDiffTools;
            AppSettings.DiffVerticalRulerPosition.Value = originalRuler;
            AppSettings.UseGitColoring.Value = originalGitColoring;
            AppSettings.ReverseGitColoring.Value = originalReverseColoring;
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void Detailed_settings_should_roundtrip_its_original_values()
    {
        SettingsSource settings = AppSettings.SettingsContainer;
        bool originalMergeLanes = AppSettings.MergeGraphLanesHavingCommonParent.Value;
        bool originalDiagonals = AppSettings.RenderGraphWithDiagonals.Value;
        bool originalStraighten = AppSettings.StraightenGraphDiagonals.Value;
        bool? originalRemotes = DetailedSettings.GetRemoteBranchesDirectlyFromRemote[settings];
        bool? originalLogMessages = DetailedSettings.AddMergeLogMessages[settings];
        object? originalMessageCount = DetailedSettings.MergeLogMessagesCount[settings];
        try
        {
            AppSettings.MergeGraphLanesHavingCommonParent.Value = true;
            AppSettings.RenderGraphWithDiagonals.Value = false;
            AppSettings.StraightenGraphDiagonals.Value = true;
            DetailedSettings.GetRemoteBranchesDirectlyFromRemote[settings] = false;
            DetailedSettings.AddMergeLogMessages[settings] = true;
            DetailedSettings.MergeLogMessagesCount[settings] = 12;

            DetailedSettingsPage page = new();
            _ = page.GuiControl;
            page.LoadSettings();
            CheckBox mergeGraphLanesHavingCommonParent = page.FindControl<CheckBox>("chkMergeGraphLanesHavingCommonParent")!;
            CheckBox renderGraphWithDiagonals = page.FindControl<CheckBox>("chkRenderGraphWithDiagonals")!;
            CheckBox straightenGraphDiagonals = page.FindControl<CheckBox>("chkStraightenGraphDiagonals")!;
            CheckBox remotesFromServer = page.FindControl<CheckBox>("chkRemotesFromServer")!;
            CheckBox addLogMessages = page.FindControl<CheckBox>("addLogMessages")!;
            TextBox numberOfMessages = page.FindControl<TextBox>("nbMessages")!;
            mergeGraphLanesHavingCommonParent.IsChecked.Should().BeTrue();
            renderGraphWithDiagonals.IsChecked.Should().BeFalse();
            straightenGraphDiagonals.IsChecked.Should().BeTrue();
            remotesFromServer.IsChecked.Should().BeFalse();
            addLogMessages.IsChecked.Should().BeTrue();
            numberOfMessages.Text.Should().Be("12");

            mergeGraphLanesHavingCommonParent.IsChecked = false;
            renderGraphWithDiagonals.IsChecked = true;
            straightenGraphDiagonals.IsChecked = false;
            remotesFromServer.IsChecked = true;
            addLogMessages.IsChecked = false;
            numberOfMessages.Text = "24";
            page.SaveSettings();

            AppSettings.MergeGraphLanesHavingCommonParent.Value.Should().BeFalse();
            AppSettings.RenderGraphWithDiagonals.Value.Should().BeTrue();
            AppSettings.StraightenGraphDiagonals.Value.Should().BeFalse();
            DetailedSettings.GetRemoteBranchesDirectlyFromRemote.ValueOrDefault(settings).Should().BeTrue();
            DetailedSettings.AddMergeLogMessages.ValueOrDefault(settings).Should().BeFalse();
            DetailedSettings.MergeLogMessagesCount.ValueOrDefault(settings).Should().Be(24);
        }
        finally
        {
            AppSettings.MergeGraphLanesHavingCommonParent.Value = originalMergeLanes;
            AppSettings.RenderGraphWithDiagonals.Value = originalDiagonals;
            AppSettings.StraightenGraphDiagonals.Value = originalStraighten;
            DetailedSettings.GetRemoteBranchesDirectlyFromRemote[settings] = originalRemotes;
            DetailedSettings.AddMergeLogMessages[settings] = originalLogMessages;
            DetailedSettings.MergeLogMessagesCount[settings] = originalMessageCount;
        }
    }

    [AvaloniaTest]
    public void Diff_viewer_settings_should_preserve_original_translation_keys_and_tooltips()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        DiffViewerSettingsPage page = new();

        page.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(
            nameof(DiffViewerSettingsPage), "gbGeneral", "Text", "General");
        translation.Received(1).AddTranslationItem(
            nameof(DiffViewerSettingsPage), "chkContScrollToNextFileOnlyWithAlt", "Text", GitUI.TranslatedStrings.ContScrollToNextFileOnlyWithAlt);
        translation.Received(1).AddTranslationItem(
            nameof(DiffViewerSettingsPage),
            "chkShowAllCustomDiffTools",
            "ToolTipText",
            "Show all configured difftools in a dropdown.\nThe primary difftool can still be selected by clicking the main menu entry.");
        translation.Received(1).AddTranslationItem(
            nameof(DiffViewerSettingsPage),
            "_saveCurrentViewSettingsAsDefaultTooltip",
            "Text",
            Arg.Any<string>());
        ToolTip.GetTip(page.FindControl<Button>("btnSaveCurrentViewSettingsAsDefault")!)
            .Should().BeOfType<string>().Which.Should().Contain("Saves all current view settings");
        foreach (string name in new[]
        {
            "chkRememberDiffAppearancePreference", "chkShowDiffForAllParents", "chkShowAllCustomDiffTools",
            "chkUseGitColoring", "chkUseGEThemeGitColoring",
        })
        {
            SettingsCheckBox checkbox = page.FindControl<SettingsCheckBox>(name)!;
            Control icon = checkbox.FindControl<Control>("pictureBox")!;
            checkbox.ToolTipText.Should().NotBeNullOrEmpty();
            icon.IsVisible.Should().BeTrue();
            ToolTip.GetTip(icon).Should().Be(checkbox.ToolTipText);
        }
    }
}
