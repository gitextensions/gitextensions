using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitCommands.Config;
using GitCommands.DiffMergeTools;
using GitCommands.Settings;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Settings;
using GitExtensions.Platform;
using GitExtensions.Platform.Host;
using GitUI.Compat;
using GitUI.Properties;
using Microsoft;
using ResourceManager;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public partial class GitConfigSettingsPage : GitConfigBaseSettingsPage
{
    private readonly TranslationString _selectFile = new("Select file");
    private readonly GitConfigSettingsPageController _controller;
    private DiffMergeToolConfigurationManager? _diffMergeToolConfigurationManager;

    [GeneratedRegex(@"\$(?:LOCAL|REMOTE|BASE|MERGED)", RegexOptions.ExplicitCapture)]
    private static partial Regex WslRebaseRegex { get; }

    public GitConfigSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public GitConfigSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        _controller = new GitConfigSettingsPageController();
        pictureBox1.Source = Images.StatusBadgeError;

        _NO_TRANSLATE_cboMergeTool.ItemsSource = RegisteredDiffMergeTools.All(DiffMergeToolType.Merge).ToArray();
        _NO_TRANSLATE_cboDiffTool.ItemsSource = RegisteredDiffMergeTools.All(DiffMergeToolType.Diff).ToArray();
        ConfigureToolControls(_NO_TRANSLATE_cboMergeTool, txtMergeToolPath, btnMergeToolBrowse, txtMergeToolCommand, btnMergeToolCommandSuggest);
        ConfigureToolControls(_NO_TRANSLATE_cboDiffTool, txtDiffToolPath, btnDiffToolBrowse, txtDiffToolCommand, btnDiffToolCommandSuggest);

        WireEvents();
        InitializeComplete();
    }

    private string? AdaptCommandIfWsl(string? command)
    {
        if (string.IsNullOrEmpty(command) || !PathUtil.IsWslPath(Module?.WorkingDir))
        {
            return command;
        }

        // Replace "D:" with "/mnt/d"
        int colonIndex = command.IndexOf(':');
        if (colonIndex == (command[0] == '"' ? 2 : 1))
        {
            int windowsDriveIndex = colonIndex - 1;
            command = $"{command[..windowsDriveIndex]}/mnt/{char.ToLower(command[windowsDriveIndex])}{command[(colonIndex + 1)..]}";
        }

        return WslRebaseRegex.Replace(command, @"$(wslpath -aw $&)").ToPosixPath();
    }

    protected override void Init(ISettingsPageHost pageHost)
    {
        base.Init(pageHost);
        if (CurrentSettings is null)
        {
            CommonLogic.FillEncodings(Global_FilesEncoding);
            return;
        }

        _diffMergeToolConfigurationManager = new DiffMergeToolConfigurationManager(() => CurrentSettings);

        CommonLogic.FillEncodings(Global_FilesEncoding);
        cbxCredentialHelper.ItemsSource = GetCredentialHelpers();
        GlobalEditor.ItemsSource = EditorHelper.GetEditors()
            .Select(AdaptCommandIfWsl)
            .WhereNotNull()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(GitConfigSettingsPage));

    public override void OnPageShown()
    {
        if (CurrentSettings is null)
        {
            return;
        }

        bool canFindGitCmd = CheckSettingsLogic.CanFindGitCmd();
        GlobalUserName.IsEnabled = canFindGitCmd;
        GlobalUserEmail.IsEnabled = canFindGitCmd;
        GlobalEditor.IsEnabled = canFindGitCmd;
        txtCommitTemplatePath.IsEnabled = canFindGitCmd;
        _NO_TRANSLATE_cboMergeTool.IsEnabled = canFindGitCmd;
        _NO_TRANSLATE_cboDiffTool.IsEnabled = canFindGitCmd;
        InvalidGitPathGlobal.IsVisible = !canFindGitCmd;

        ConfigureToolControls(_NO_TRANSLATE_cboMergeTool, txtMergeToolPath, btnMergeToolBrowse, txtMergeToolCommand, btnMergeToolCommandSuggest);
        ConfigureToolControls(_NO_TRANSLATE_cboDiffTool, txtDiffToolPath, btnDiffToolBrowse, txtDiffToolCommand, btnDiffToolCommandSuggest);

        if (ReadOnly)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReadOnly)
                {
                    return;
                }

                // Unselect has no effect in SettingsToPage because ComboBox asynchronously lives its own life
                ComboBox[] comboBoxes = [cbxCredentialHelper, GlobalEditor];
                foreach (ComboBox comboBox in comboBoxes)
                {
                    comboBox.ApplyTemplate();
                    TextBox? editor = comboBox.GetVisualDescendants().OfType<TextBox>()
                        .FirstOrDefault(control => control.Name == "PART_EditableTextBox");
                    if (editor is not null)
                    {
                        int end = comboBox.Text?.Length ?? 0;
                        editor.CaretIndex = end;
                        editor.SelectionStart = end;
                        editor.SelectionEnd = end;
                    }
                }
            }, DispatcherPriority.Loaded);
        }
    }

    protected override void SettingsToPage()
    {
        if (CurrentSettings is null)
        {
            return;
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);

        string? mergeTool = _diffMergeToolConfigurationManager.ConfiguredMergeTool;
        string? diffTool = _diffMergeToolConfigurationManager.ConfiguredDiffTool;

        Global_FilesEncoding.SelectedItem = new GitEncodingSettingsGetter(CurrentSettings).FilesEncoding;
        GlobalUserName.Text = CurrentSettings.GetValue(SettingKeyString.UserName);
        GlobalUserEmail.Text = CurrentSettings.GetValue(SettingKeyString.UserEmail);
        GlobalEditor.Text = CurrentSettings.GetValue("core.editor");
        txtCommitTemplatePath.Text = CurrentSettings.GetValue("commit.template");

        // Hide credential helper because EffectiveGitConfigSettings can only return the last value
        GitConfigSettings? gitConfigSettings = TryGetGitConfigSettings(CurrentSettings);
        bool showCredentialHelper = gitConfigSettings is not null;
        lblCredentialHelper.IsVisible = showCredentialHelper;
        cbxCredentialHelper.IsVisible = showCredentialHelper;
        if (gitConfigSettings is not null)
        {
            IReadOnlyList<string> values = gitConfigSettings.GetValues(SettingKeyString.CredentialHelper);
            cbxCredentialHelper.IsEnabled = values.Count <= 1;
            cbxCredentialHelper.Text = string.Join(", ", values);
        }

        _NO_TRANSLATE_cboMergeTool.Text = mergeTool;

        // Cross-platform constraint: supplement the shared search with native installation locations.
        txtMergeToolPath.Text = PlatformToolLocator.Current.GetToolPath(_diffMergeToolConfigurationManager, mergeTool, DiffMergeToolType.Merge, CurrentSettings);
        txtMergeToolCommand.Text = PlatformToolLocator.Current.GetToolCommand(_diffMergeToolConfigurationManager, mergeTool, DiffMergeToolType.Merge, CurrentSettings);

        _NO_TRANSLATE_cboDiffTool.Text = diffTool;
        txtDiffToolPath.Text = PlatformToolLocator.Current.GetToolPath(_diffMergeToolConfigurationManager, diffTool, DiffMergeToolType.Diff, CurrentSettings);
        txtDiffToolCommand.Text = PlatformToolLocator.Current.GetToolCommand(_diffMergeToolConfigurationManager, diffTool, DiffMergeToolType.Diff, CurrentSettings);

        AutoCRLFType? autocrlf = ((ISettingsValueGetter)CurrentSettings).GetValue<AutoCRLFType>("core.autocrlf");
        globalAutoCrlfFalse.IsChecked = autocrlf is AutoCRLFType.@false;
        globalAutoCrlfInput.IsChecked = autocrlf is AutoCRLFType.input;
        globalAutoCrlfTrue.IsChecked = autocrlf is AutoCRLFType.@true;
        globalAutoCrlfNotSet.IsChecked = autocrlf is null;

        base.SettingsToPage();
    }

    private void WireEvents()
    {
        btnMergeToolCommandSuggest.Click += btnMergeToolCommandSuggest_Click;
        btnDiffToolCommandSuggest.Click += btnDiffToolCommandSuggest_Click;
        btnMergeToolBrowse.Click += btnMergeToolBrowse_Click;
        btnDiffToolBrowse.Click += btnDiffToolBrowse_Click;
        btnCommitTemplateBrowse.Click += btnCommitTemplateBrowse_Click;
        ConfigureEncoding.Click += ConfigureEncoding_Click;
        txtMergeToolPath.LostFocus += txtDiffMergeToolPath_LostFocus;
        txtDiffToolPath.LostFocus += txtDiffMergeToolPath_LostFocus;
        txtMergeToolPath.TextChanged += txtMergeToolPath_TextChanged;
        txtDiffToolPath.TextChanged += txtDiffToolPath_TextChanged;
        _NO_TRANSLATE_cboMergeTool.TextChanged += cboMergeTool_TextChanged;
        _NO_TRANSLATE_cboDiffTool.TextChanged += cboDiffTool_TextChanged;
    }

    /// <summary>
        /// silently does not save some settings if Git is not configured correctly
        /// (user notification is done elsewhere).
        /// </summary>
    protected override void PageToSettings()
    {
        if (CurrentSettings is null)
        {
            return;
        }

        new GitEncodingSettingsSetter(CurrentSettings).FilesEncoding = Global_FilesEncoding.SelectedItem as Encoding;

        base.PageToSettings();
        if (!CheckSettingsLogic.CanFindGitCmd())
        {
            return;
        }

        CurrentSettings.SetValue(SettingKeyString.UserName, GlobalUserName.Text);
        CurrentSettings.SetValue(SettingKeyString.UserEmail, GlobalUserEmail.Text);
        CurrentSettings.SetValue("commit.template", txtCommitTemplatePath.Text);
        CurrentSettings.SetValue("core.editor", GlobalEditor.Text.ConvertPathToGitSetting());
        if (cbxCredentialHelper.IsEnabled)
        {
            CurrentSettings.SetValue(SettingKeyString.CredentialHelper, cbxCredentialHelper.Text);
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);
        DiffMergeToolConfigurationManager manager = _diffMergeToolConfigurationManager;

        // TODO: why use GUI???
        SaveTool(DiffMergeToolType.Diff, _NO_TRANSLATE_cboDiffTool.Text, txtDiffToolPath.Text, txtDiffToolCommand.Text);

        // TODO: merge.guitool???
        SaveTool(DiffMergeToolType.Merge, _NO_TRANSLATE_cboMergeTool.Text, txtMergeToolPath.Text, txtMergeToolCommand.Text);

        AutoCRLFType? autoCrlf = globalAutoCrlfFalse.IsChecked == true ? AutoCRLFType.@false
            : globalAutoCrlfInput.IsChecked == true ? AutoCRLFType.input
            : globalAutoCrlfTrue.IsChecked == true ? AutoCRLFType.@true
            : null;
        CurrentSettings.SetValue("core.autocrlf", autoCrlf?.ToString());

        void SaveTool(DiffMergeToolType toolType, string? toolName, string? path, string? command)
        {
            if (string.IsNullOrWhiteSpace(toolName))
            {
                manager.UnsetCurrentTool(toolType);
                return;
            }

            manager.ConfigureDiffMergeTool(toolName, toolType, path ?? string.Empty, command ?? string.Empty);
        }
    }

    private IReadOnlyList<string> GetCredentialHelpers()
    {
        const string gitCredentialHelperPrefix = "git-credential-";
        List<string> helpers = [];
        if (AppPlatform.IsWindows)
        {
            helpers.AddRange(PathUtil.IsWslPath(Module?.WorkingDir)
                ? FindGitCredentialHelpers().Select(path => path.ToWslPath().Replace(" ", @"\ "))
                : FindGitCredentialHelpers().Select(GetCredentialHelperName));
        }

        helpers.AddRange(["oauth", "store", "cache"]);
        return helpers.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        static IEnumerable<string> FindGitCredentialHelpers()
        {
            try
            {
                string? gitDir = Path.GetDirectoryName(AppSettings.GitCommand);
                if (gitDir?.EndsWith("bin", StringComparison.OrdinalIgnoreCase) is true)
                {
                    gitDir = Path.GetDirectoryName(gitDir);
                }

                return !Directory.Exists(gitDir)
                    ? []
                    : Directory.GetFiles(gitDir, $"{gitCredentialHelperPrefix}*.exe", SearchOption.AllDirectories)
                        .Where(path => !path.Contains("git-credential-helper-selector", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception exception)
            {
                Trace.Write(exception);
                return [];
            }
        }

        static string GetCredentialHelperName(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            return name.StartsWith(gitCredentialHelperPrefix, StringComparison.OrdinalIgnoreCase)
                ? name[gitCredentialHelperPrefix.Length..]
                : path;
        }
    }

#pragma warning disable VSTHRD200 // Preserve the original browser method name while awaiting the native picker.
    private async Task BrowseDiffMergeTool(DiffMergeToolType toolType)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        SettingsSource? settings = CurrentSettings;
        ComboBox toolCombo = toolType == DiffMergeToolType.Diff ? _NO_TRANSLATE_cboDiffTool : _NO_TRANSLATE_cboMergeTool;
        TextBox pathTextBox = toolType == DiffMergeToolType.Diff ? txtDiffToolPath : txtMergeToolPath;
        TextBox commandTextBox = toolType == DiffMergeToolType.Diff ? txtDiffToolCommand : txtMergeToolCommand;
        string? toolName = toolCombo.Text;
        string? previousPath = pathTextBox.Text;
        string? previousCommand = commandTextBox.Text;
        if (topLevel is null || settings is null || ReadOnly || string.IsNullOrWhiteSpace(toolName))
        {
            return;
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);
        DiffMergeToolConfiguration config = PlatformToolLocator.Current.LoadDiffMergeToolConfig(_diffMergeToolConfigurationManager, toolName, null, settings);
        string initialDirectory = _controller.GetInitialDirectory(previousPath ?? string.Empty, config.Path);
        string? selectedPath = await CommonLogic.SelectFile(
            this,
            initialDirectory,
            new FilePickerFileType(config.ExeFileName) { Patterns = [config.ExeFileName] },
            prev: null,
            title: _selectFile.Text);

        // The native picker can return after the scope, tool or command has changed.
        if (selectedPath is null || ReadOnly || !ReferenceEquals(settings, CurrentSettings)
            || !ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) || toolCombo.Text != toolName
            || pathTextBox.Text != previousPath || commandTextBox.Text != previousCommand)
        {
            return;
        }

        pathTextBox.Text = selectedPath.ToPosixPath();
        if (toolType == DiffMergeToolType.Diff)
        {
            SuggestDiffToolCommand();
        }
        else
        {
            SuggestMergeToolCommand();
        }
    }
#pragma warning restore VSTHRD200

    private void SuggestDiffToolCommand()
    {
        string? toolName = _NO_TRANSLATE_cboDiffTool.Text;
        if (string.IsNullOrWhiteSpace(toolName))
        {
            txtDiffToolCommand.Text = string.Empty;
            return;
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);
        DiffMergeToolConfiguration config = PlatformToolLocator.Current.LoadDiffMergeToolConfig(_diffMergeToolConfigurationManager, toolName, txtDiffToolPath.Text, CurrentSettings);
        txtDiffToolCommand.Text = AdaptCommandIfWsl(config.FullDiffCommand);
    }

    private void SuggestMergeToolCommand()
    {
        string? toolName = _NO_TRANSLATE_cboMergeTool.Text;
        if (string.IsNullOrWhiteSpace(toolName))
        {
            txtMergeToolCommand.Text = string.Empty;
            return;
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);
        DiffMergeToolConfiguration config = PlatformToolLocator.Current.LoadDiffMergeToolConfig(_diffMergeToolConfigurationManager, toolName, txtMergeToolPath.Text, CurrentSettings);
        txtMergeToolCommand.Text = AdaptCommandIfWsl(config.FullMergeCommand);
    }

    private void btnMergeToolCommandSuggest_Click(object? sender, EventArgs e)
        => SuggestMergeToolCommand();

    private void btnDiffToolCommandSuggest_Click(object? sender, EventArgs e)
        => SuggestDiffToolCommand();

    private void txtDiffMergeToolPath_LostFocus(object? sender, EventArgs e)
    {
        if (sender is TextBox path)
        {
            path.Text = path.Text.ToPosixPath();
        }
    }

    private void txtMergeToolPath_TextChanged(object? sender, EventArgs e)
    {
        if (IsLoadingSettings || !txtMergeToolPath.IsFocused || sender != txtMergeToolPath)
        {
            return;
        }

        // we only want to suggest command for known built-in tool types
        string? toolName = _NO_TRANSLATE_cboMergeTool.Text;
        if (!string.IsNullOrWhiteSpace(toolName) && RegisteredDiffMergeTools.All(DiffMergeToolType.Merge).Contains(toolName))
        {
            SuggestMergeToolCommand();
        }
    }

    private void txtDiffToolPath_TextChanged(object? sender, EventArgs e)
    {
        if (IsLoadingSettings || !txtDiffToolPath.IsFocused || sender != txtDiffToolPath)
        {
            return;
        }

        // we only want to suggest command for known built-in tool types
        string? toolName = _NO_TRANSLATE_cboDiffTool.Text;
        if (!string.IsNullOrWhiteSpace(toolName) && RegisteredDiffMergeTools.All(DiffMergeToolType.Diff).Contains(toolName))
        {
            SuggestDiffToolCommand();
        }
    }

    private void btnMergeToolBrowse_Click(object? sender, EventArgs e)
        => this.InvokeAndForget(() => BrowseDiffMergeTool(DiffMergeToolType.Merge));

    private void cboDiffTool_TextChanged(object? sender, EventArgs e)
        => ToolChanged(DiffMergeToolType.Diff);

    private void cboMergeTool_TextChanged(object? sender, EventArgs e)
        => ToolChanged(DiffMergeToolType.Merge);

    private void btnDiffToolBrowse_Click(object? sender, EventArgs e)
        => this.InvokeAndForget(() => BrowseDiffMergeTool(DiffMergeToolType.Diff));

    private void btnCommitTemplateBrowse_Click(object? sender, EventArgs e)
    {
        this.InvokeAndForget(async () =>
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(this);
            SettingsSource? settings = CurrentSettings;
            if (topLevel is null || settings is null || ReadOnly)
            {
                return;
            }

            string? previousPath = txtCommitTemplatePath.Text;
            string initialDirectory = Path.GetDirectoryName(previousPath) ?? Module?.WorkingDir ?? ".";
            string? selectedPath = await CommonLogic.SelectFile(
                this,
                initialDirectory,
                new FilePickerFileType("*.txt") { Patterns = ["*.txt"] },
                prev: null);

            // Apply an accepted picker reply to the same native settings editor.
            if (selectedPath is not null && !ReadOnly && ReferenceEquals(settings, CurrentSettings)
                && ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) && txtCommitTemplatePath.Text == previousPath)
            {
                txtCommitTemplatePath.Text = selectedPath;
            }
        });
    }

    private void ConfigureEncoding_Click(object? sender, EventArgs e)
    {
        using FormAvailableEncodings dialog = new();
        if (dialog.ShowDialog(ApplicationForms.FindTopLevel(this) as GitExtensions.Shims.WinForms.IWin32Window)
            == GitExtensions.Shims.WinForms.DialogResult.OK)
        {
            CommonLogic.FillEncodings(Global_FilesEncoding);
        }
    }

    private void ToolChanged(DiffMergeToolType toolType)
    {
        ComboBox combo = toolType == DiffMergeToolType.Diff ? _NO_TRANSLATE_cboDiffTool : _NO_TRANSLATE_cboMergeTool;
        TextBox path = toolType == DiffMergeToolType.Diff ? txtDiffToolPath : txtMergeToolPath;
        TextBox command = toolType == DiffMergeToolType.Diff ? txtDiffToolCommand : txtMergeToolCommand;
        Button browse = toolType == DiffMergeToolType.Diff ? btnDiffToolBrowse : btnMergeToolBrowse;
        Button suggest = toolType == DiffMergeToolType.Diff ? btnDiffToolCommandSuggest : btnMergeToolCommandSuggest;
        ConfigureToolControls(combo, path, browse, command, suggest);

        if (IsLoadingSettings || string.IsNullOrWhiteSpace(combo.Text))
        {
            if (!IsLoadingSettings)
            {
                path.Text = string.Empty;
                command.Text = string.Empty;
            }

            return;
        }

        Validates.NotNull(_diffMergeToolConfigurationManager);
        string toolPath = PlatformToolLocator.Current.GetToolPath(_diffMergeToolConfigurationManager, combo.Text, toolType, CurrentSettings);
        if (string.IsNullOrWhiteSpace(toolPath))
        {
            path.Text = string.Empty;
            command.Text = string.Empty;
            return;
        }

        path.Text = toolPath;
        command.Text = PlatformToolLocator.Current.GetToolCommand(_diffMergeToolConfigurationManager, combo.Text, toolType, CurrentSettings);
    }

    private static void ConfigureToolControls(ComboBox combo, TextBox path, Button browse, TextBox command, Button suggest)
    {
        bool enabled = combo.IsEnabled && !string.IsNullOrWhiteSpace(combo.Text);
        path.IsEnabled = enabled;
        browse.IsEnabled = enabled;
        command.IsEnabled = enabled;
        suggest.IsEnabled = enabled;
    }

    private static GitConfigSettings? TryGetGitConfigSettings(SettingsSource settingsSource)
        => settingsSource is SettingsSource<IPersistentConfigValueStore> persistentSettingsSource
            ? persistentSettingsSource.ConfigValueStore as GitConfigSettings
            : settingsSource is SettingsSource<IConfigValueStore> otherGenericSettingsSource
                ? otherGenericSettingsSource.ConfigValueStore as GitConfigSettings
                : null;
}
