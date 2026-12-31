using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using GitUI.Hotkey;
using GitUI.Shells;
using ResourceManager;
using ResourceManager.Hotkey;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class FormBrowseRepoSettingsPage : SettingsPageWithHeader
{
    private readonly TranslationString _outputHistoryTooltip
        = new("""
              The output displayed in the process dialog and some trace output is retained and shown in the output history.

              - With this set, the output history is displayed in a tab in the lower pane of the Browse Repository window.
              - With this unset, the output history is displayed in a panel docked to the lower left corner of the Browse Repository window.

              Focus the output history and (when displayed as panel) toggle its visibility using the hotkey {0}.
              """);
    private readonly IShellProvider _shellProvider;
    private int _cboTerminalPreviousIndex = -1;

    public FormBrowseRepoSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public FormBrowseRepoSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        cboTerminal.SelectionChanged += cboTerminal_SelectionChangeCommitted;
        NativeComboBoxInteraction.AddEnterHandler(cboTerminal, cboTerminal_Enter);

        // The native page can measure translated content when it enters the layout.
        Loaded += (_, _) => OnRuntimeLoad();
        InitializeComplete();
        _shellProvider = serviceProvider.GetService(typeof(IShellProvider)) as IShellProvider ?? new ShellProvider();
        string hotkey = serviceProvider.GetService(typeof(IHotkeySettingsManager)) is IHotkeySettingsManager manager
            ? manager.LoadHotkeys(FormBrowse.HotkeySettingsName)
                .GetShortcutDisplay(FormBrowse.Command.FocusOutputHistoryAndToggleIfPanel)
            : string.Empty;
        chkShowOutputHistoryAsTab.ToolTipText = string.Format(_outputHistoryTooltip.Text, hotkey);
    }

    protected override void Init(ISettingsPageHost pageHost)
    {
        base.Init(pageHost);
    }

    protected override void OnRuntimeLoad()
    {
        // align 1st columns across all tables
        tlpnlGeneral.AdjustWidthToSize(0, lblDefaultShell, chkUseBrowseForFileHistory, chkUseDiffViewerForBlame, chkShowFindInCommitFilesGitGrep, chkShowRevisionGridTooltip, chkShowConsoleTab, chkShowGpgInformation);
        tlpnlTabs.AdjustWidthToSize(0, lblDefaultShell, chkUseBrowseForFileHistory, chkUseDiffViewerForBlame, chkShowFindInCommitFilesGitGrep, chkShowRevisionGridTooltip, chkShowConsoleTab, chkShowGpgInformation);

        base.OnRuntimeLoad();
    }

    protected override void PageToSettings()
    {
        AppSettings.ShowConEmuTab.Value = chkShowConsoleTab.Checked;
        AppSettings.UseBrowseForFileHistory.Value = chkUseBrowseForFileHistory.Checked;
        AppSettings.UseDiffViewerForBlame.Value = chkUseDiffViewerForBlame.Checked;
        AppSettings.ShowGpgInformation.Value = chkShowGpgInformation.Checked;
        AppSettings.ShowFindInCommitFilesGitGrep.Value = chkShowFindInCommitFilesGitGrep.Checked;
        AppSettings.ShowRevisionGridTooltips.Value = chkShowRevisionGridTooltip.Checked;
        AppSettings.SessionRefsFilters.Value = txtSessionRefsFilters.Text ?? string.Empty;

        int outputHistoryDepth = (int)(_NO_TRANSLATE_OutputHistoryDepth.Value ?? 0);
        bool changed = AppSettings.ShowOutputHistoryAsTab != chkShowOutputHistoryAsTab.Checked || AppSettings.OutputHistoryDepth != outputHistoryDepth;
        if (changed)
        {
            AppSettings.ShowOutputHistoryAsTab.Value = chkShowOutputHistoryAsTab.Checked;
            AppSettings.OutputHistoryDepth.Value = outputHistoryDepth;
            AppSettings.OutputHistoryPanelVisible.Value = !chkShowOutputHistoryAsTab.Checked && outputHistoryDepth > 0;
        }

        AppSettings.ConEmuTerminal.Value = ((IShellDescriptor)cboTerminal.SelectedItem!).Name.ToLowerInvariant();

        base.PageToSettings();
    }

    protected override void SettingsToPage()
    {
        chkShowConsoleTab.Checked = AppSettings.ShowConEmuTab;
        chkUseBrowseForFileHistory.Checked = AppSettings.UseBrowseForFileHistory;
        chkUseDiffViewerForBlame.Checked = AppSettings.UseDiffViewerForBlame;
        chkShowGpgInformation.Checked = AppSettings.ShowGpgInformation;
        chkShowFindInCommitFilesGitGrep.Checked = AppSettings.ShowFindInCommitFilesGitGrep;
        chkShowRevisionGridTooltip.Checked = AppSettings.ShowRevisionGridTooltips;
        txtSessionRefsFilters.Text = AppSettings.SessionRefsFilters;
        chkShowOutputHistoryAsTab.Checked = AppSettings.ShowOutputHistoryAsTab;
        _NO_TRANSLATE_OutputHistoryDepth.Value = Math.Clamp(
            AppSettings.OutputHistoryDepth,
            (int)_NO_TRANSLATE_OutputHistoryDepth.Minimum,
            (int)_NO_TRANSLATE_OutputHistoryDepth.Maximum);

        cboTerminal.ItemsSource = _shellProvider.GetShells();
        cboTerminal.SelectedItem = _shellProvider.GetShells().FirstOrDefault(shell =>
            string.Equals(shell.Name, AppSettings.ConEmuTerminal, StringComparison.InvariantCultureIgnoreCase));

        base.SettingsToPage();
    }

    public static SettingsPageReference GetPageReference()
    {
        return new SettingsPageReferenceByType(typeof(FormBrowseRepoSettingsPage));
    }

    private void cboTerminal_SelectionChangeCommitted(object? sender, SelectionChangedEventArgs e)
    {
        if (IsLoadingSettings || cboTerminal.SelectedItem is not IShellDescriptor shell)
        {
            return;
        }

        if (shell.HasExecutable)
        {
            return;
        }

        MessageBoxes.ShellNotFound(ApplicationForms.FindTopLevel(this) as WinFormsShims.IWin32Window);
        cboTerminal.SelectedIndex = _cboTerminalPreviousIndex;
    }

    private void cboTerminal_Enter(object? sender, RoutedEventArgs e)
    {
        _cboTerminalPreviousIndex = cboTerminal.SelectedIndex;
    }
}
