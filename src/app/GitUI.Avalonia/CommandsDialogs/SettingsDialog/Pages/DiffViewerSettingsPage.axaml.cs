using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitUI.UserControls.RevisionGrid;
using GitUI.UserControls.Settings;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class DiffViewerSettingsPage : SettingsPageWithHeader
{
#pragma warning disable SX1309 // Preserve the source Designer component name.
    private readonly GitUI.Compat.Components.ToolTip toolTip = new();
#pragma warning restore SX1309

    private const string DiffAppearanceToolTip = "Diff appearance: patch (default), Git word-diff or Difftastic.";
    private const string ShowAllDiffToolsToolTip = "Show all configured difftools in a dropdown.\nThe primary difftool can still be selected by clicking the main menu entry.";
    private const string GitColoringToolTip = "Use Git coloring engine to show moved code etc.\n";
    private const string ReverseGitColoringToolTip = "Color the background at changes (invert colors).";

    private readonly TranslationString _saveCurrentViewSettingsAsDefaultTooltip = new("""
        Saves all current view settings as the default for future sessions.
        Note: The checkboxes 'Remember the "xyz" preference' only affect the running instance
        as long as the default has not been saved. These preference values are held in memory
        and must be explicitly saved to become persistent defaults.
        """);

    public DiffViewerSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public DiffViewerSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        btnSaveCurrentViewSettingsAsDefault.Click += btnSaveCurrentViewSettingsAsDefault_Click;
        chkUseGitColoring.CheckedChanged += chkUseGitColoring_CheckedChanged;
        ConfigureTranslatedText();
        ConfigureToolTips();
        InitializeComplete();
    }

    protected override void SettingsToPage()
    {
        chkRememberIgnoreWhiteSpacePreference.IsChecked = AppSettings.RememberIgnoreWhiteSpacePreference;
        chkOmitUninterestingDiff.IsChecked = AppSettings.OmitUninterestingDiff;
        chkRememberShowEntireFilePreference.IsChecked = AppSettings.RememberShowEntireFilePreference;
        chkRememberDiffAppearancePreference.Checked = AppSettings.RememberDiffDisplayAppearance;
        chkRememberShowNonPrintingCharsPreference.IsChecked = AppSettings.RememberShowNonPrintingCharsPreference;
        chkRememberNumberOfContextLines.IsChecked = AppSettings.RememberNumberOfContextLines;
        chkRememberShowSyntaxHighlightingInDiff.IsChecked = AppSettings.RememberShowSyntaxHighlightingInDiff;
        chkOpenSubmoduleDiffInSeparateWindow.IsChecked = AppSettings.OpenSubmoduleDiffInSeparateWindow;
        chkContScrollToNextFileOnlyWithAlt.IsChecked = AppSettings.AutomaticContinuousScroll;
        chkShowDiffForAllParents.Checked = AppSettings.ShowDiffForAllParents;
        chkShowAllCustomDiffTools.Checked = AppSettings.ShowAvailableDiffTools;
        VerticalRulerPosition.Value = AppSettings.DiffVerticalRulerPosition;
        MaxDiffFileSize.Value = Math.Clamp(AppSettings.MaxDiffFileSizeMb, MaxDiffFileSize.Minimum, MaxDiffFileSize.Maximum);
        chkUseGitColoring.Checked = AppSettings.UseGitColoring;
        chkUseGEThemeGitColoring.Checked = AppSettings.ReverseGitColoring;
        chkUseGEThemeGitColoring.IsEnabled = chkUseGitColoring.Checked;

        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.RememberIgnoreWhiteSpacePreference.Value = chkRememberIgnoreWhiteSpacePreference.IsChecked == true;
        AppSettings.OmitUninterestingDiff.Value = chkOmitUninterestingDiff.IsChecked == true;
        AppSettings.RememberShowEntireFilePreference.Value = chkRememberShowEntireFilePreference.IsChecked == true;
        AppSettings.RememberDiffDisplayAppearance.Value = chkRememberDiffAppearancePreference.Checked;
        AppSettings.RememberShowNonPrintingCharsPreference.Value = chkRememberShowNonPrintingCharsPreference.IsChecked == true;
        AppSettings.RememberNumberOfContextLines.Value = chkRememberNumberOfContextLines.IsChecked == true;
        AppSettings.RememberShowSyntaxHighlightingInDiff.Value = chkRememberShowSyntaxHighlightingInDiff.IsChecked == true;
        AppSettings.OpenSubmoduleDiffInSeparateWindow.Value = chkOpenSubmoduleDiffInSeparateWindow.IsChecked == true;
        AppSettings.AutomaticContinuousScroll.Value = chkContScrollToNextFileOnlyWithAlt.IsChecked == true;
        AppSettings.ShowDiffForAllParents.Value = chkShowDiffForAllParents.Checked;
        AppSettings.ShowAvailableDiffTools.Value = chkShowAllCustomDiffTools.Checked;
        AppSettings.DiffVerticalRulerPosition.Value = Convert.ToInt32(VerticalRulerPosition.Value);
        AppSettings.MaxDiffFileSizeMb.Value = Convert.ToInt32(MaxDiffFileSize.Value);
        AppSettings.UseGitColoring.Value = chkUseGitColoring.Checked;
        AppSettings.ReverseGitColoring.Value = chkUseGEThemeGitColoring.Checked;

        base.PageToSettings();
    }

    private void chkUseGitColoring_CheckedChanged(object? sender, EventArgs e)
        => chkUseGEThemeGitColoring.IsEnabled = chkUseGitColoring.Checked;

    public override void AddTranslationItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        base.AddTranslationItems(translation);
        AddToolTip(nameof(chkRememberDiffAppearancePreference), DiffAppearanceToolTip);
        AddToolTip(nameof(chkShowAllCustomDiffTools), ShowAllDiffToolsToolTip);
        AddToolTip(nameof(chkUseGitColoring), GitColoringToolTip);
        AddToolTip(nameof(chkUseGEThemeGitColoring), ReverseGitColoringToolTip);

        void AddToolTip(string name, string source)
            => translation.AddTranslationItem(nameof(DiffViewerSettingsPage), name, "ToolTipText", source);
    }

    public override void TranslateItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        base.TranslateItems(translation);
        ConfigureTranslatedText();
        ConfigureToolTips(translation);
    }

    private void btnSaveCurrentViewSettingsAsDefault_Click(object? sender, EventArgs e)
        => RevisionGridMenuCommands.SaveCurrentViewSettingsAsDefault();

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(DiffViewerSettingsPage));

    private void ConfigureTranslatedText()
    {
        chkShowDiffForAllParents.Text = TranslatedStrings.ShowDiffForAllParentsText;
        chkContScrollToNextFileOnlyWithAlt.Content = TranslatedStrings.ContScrollToNextFileOnlyWithAlt;
    }

    private void ConfigureToolTips(GitExtensions.Extensibility.Translations.ITranslation? translation = null)
    {
        toolTip.SetToolTip(btnSaveCurrentViewSettingsAsDefault, _saveCurrentViewSettingsAsDefaultTooltip.Text);
        SetToolTip(chkRememberDiffAppearancePreference, nameof(chkRememberDiffAppearancePreference), DiffAppearanceToolTip);
        SetToolTip(chkShowDiffForAllParents, nameof(chkShowDiffForAllParents), TranslatedStrings.ShowDiffForAllParentsTooltip);
        SetToolTip(chkShowAllCustomDiffTools, nameof(chkShowAllCustomDiffTools), ShowAllDiffToolsToolTip);
        SetToolTip(chkUseGitColoring, nameof(chkUseGitColoring), GitColoringToolTip);
        SetToolTip(chkUseGEThemeGitColoring, nameof(chkUseGEThemeGitColoring), ReverseGitColoringToolTip);

        void SetToolTip(SettingsCheckBox control, string name, string source)
        {
            string text = translation?.TranslateItem(
                nameof(DiffViewerSettingsPage),
                name,
                "ToolTipText",
                () => source) ?? source;
            ToolTip.SetToolTip(control, text);
        }
    }
}
