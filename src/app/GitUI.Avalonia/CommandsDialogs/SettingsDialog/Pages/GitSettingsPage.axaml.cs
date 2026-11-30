using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public sealed partial class GitSettingsPage : SettingsPageWithHeader
{
    private const string PortableGitCommand = "Command used to run git";
    private const string PortableGlobalConfigPath =
        "By default, the global config file is located in the location stored in the environment variable $HOME.\n(This can be overridden by setting $GIT_CONFIG_GLOBAL.)";
    private const string SelectGitExecutable = "Select Git executable";

    private readonly TranslationString _envIsSetToString = new("{0} is set to: {1}");
    private readonly TranslationString _envIsNotSetString = new("{0} is not set.");

    public GitSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public GitSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        WireEvents();
        InitializeComplete();
        ConfigurePlatformControls();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(GitSettingsPage));

    public override void OnPageShown()
    {
        GitPath.Text = AppSettings.GitCommandValue;
        LinuxToolsDir.Text = AppSettings.LinuxToolsDir;
    }

    protected override void SettingsToPage()
    {
        EnvironmentConfiguration.SetEnvironmentVariables();
        const string globalConfigEnvironmentName = "GIT_CONFIG_GLOBAL";
        string displayedEnvironmentName = globalConfigEnvironmentName;
        string? environmentValue = EnvironmentConfiguration.GetEnvironmentVariable(globalConfigEnvironmentName);
        string additionalText = string.Empty;
        if (environmentValue is null)
        {
            additionalText = $"    ({string.Format(_envIsNotSetString.Text, FormatEnvironmentName(globalConfigEnvironmentName))})";
            environmentValue = EnvironmentConfiguration.GetHomeDir();
            displayedEnvironmentName = "HOME";
        }

        homeIsSetToLabel.Text = string.Format(
            _envIsSetToString.Text,
            FormatEnvironmentName(displayedEnvironmentName),
            environmentValue) + additionalText;
        GitPath.Text = AppSettings.GitCommandValue;
        LinuxToolsDir.Text = AppSettings.LinuxToolsDir;

        base.SettingsToPage();
        return;

        static string FormatEnvironmentName(string name)
            => OperatingSystem.IsWindows() ? $"%{name}%" : $"${name}";
    }

    protected override void PageToSettings()
    {
        AppSettings.GitCommandValue = GitPath.Text ?? string.Empty;
        if (OperatingSystem.IsWindows())
        {
            AppSettings.LinuxToolsDir = LinuxToolsDir.Text ?? string.Empty;
        }

        base.PageToSettings();
    }

    private void WireEvents()
    {
        BrowseGitPath.Click += BrowseGitPath_Click;
        BrowseLinuxToolsDir.Click += BrowseLinuxToolsDir_Click;
        GitPath.TextChanged += GitPath_TextChanged;
        LinuxToolsDir.TextChanged += LinuxToolsDir_TextChanged;
        downloadGitForWindows.Click += downloadGitForWindows_LinkClicked;
        ChangeHomeButton.Click += ChangeHomeButton_Click;
    }

    private void ConfigurePlatformControls()
    {
        FlatpakHostGit.Attach(this, GitPath);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        label50.IsVisible = false;
        lblGitCommand.IsVisible = false;
        _NO_TRANSLATE_lblPortableGitCommand.Text = PortableGitCommand;
        _NO_TRANSLATE_lblPortableGitCommand.IsVisible = true;
        lblShPath.IsVisible = false;
        LinuxToolsDir.IsVisible = false;
        BrowseLinuxToolsDir.IsVisible = false;
        downloadGitForWindows.IsVisible = false;
        lblGlobalConfigPath.IsVisible = false;
        _NO_TRANSLATE_lblPortableGlobalConfigPath.Text = PortableGlobalConfigPath;
        _NO_TRANSLATE_lblPortableGlobalConfigPath.IsVisible = true;
    }

    private void BrowseGitPath_Click(object? sender, EventArgs e)
        => this.InvokeAndForget(BrowseGitPathAsync);

    private async Task BrowseGitPathAsync()
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        string? previousPath = GitPath.Text;
        if (topLevel is null)
        {
            return;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
            Title = SelectGitExecutable,
            FileTypeFilter =
            [
                new FilePickerFileType("Git")
                {
                    Patterns = OperatingSystem.IsWindows() ? ["git.exe", "git.cmd"] : ["git"],
                },
                FilePickerFileTypes.All,
            ],
        };
        string? currentDirectory = Path.GetDirectoryName(previousPath);
        if (!string.IsNullOrEmpty(currentDirectory))
        {
            options.SuggestedStartLocation = await topLevel.StorageProvider.TryGetFolderFromPathAsync(currentDirectory);
        }

        IXdgDesktopPortal portal = ServiceProvider.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!await PortalPickerGuard.IsAvailableAsync(portal))
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await PortalPickerGuard.OpenFilePickerAsync(topLevel.StorageProvider, options, portal, OperatingSystem.IsLinux);
        string? path = files.FirstOrDefault()?.TryGetLocalPath();

        // Avalonia's picker can return after the path editor or its owner has changed.
        if (!string.IsNullOrEmpty(path) && GitPath.Text == previousPath
            && ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)))
        {
            GitPath.Text = path;
        }
    }

    private void BrowseLinuxToolsDir_Click(object? sender, EventArgs e)
    {
        CheckSettingsLogic.SolveLinuxToolsDir(LinuxToolsDir.Text?.Trim());
        WinFormsShims.IWin32Window owner = (TopLevel.GetTopLevel(this) as WinFormsShims.IWin32Window)!;
        string? userSelectedPath = OsShellUtil.PickFolder(owner, AppSettings.LinuxToolsDir);
        if (userSelectedPath is not null)
        {
            LinuxToolsDir.Text = userSelectedPath;
        }
    }

    private void GitPath_TextChanged(object? sender, EventArgs e)
    {
        if (!IsLoadingSettings)
        {
            // If user pastes text or types in the box be sure to validate and save in the settings.
            CheckSettingsLogic.SolveGitCommand(GitPath.Text?.Trim());
        }
    }

    private void LinuxToolsDir_TextChanged(object? sender, EventArgs e)
    {
        if (!IsLoadingSettings && OperatingSystem.IsWindows())
        {
            // If user pastes text or types in the box be sure to validate and save in the settings.
            CheckSettingsLogic.SolveLinuxToolsDir(LinuxToolsDir.Text?.Trim());
        }
    }

    private void downloadGitForWindows_LinkClicked(object? sender, EventArgs e)
        => OsShellUtil.OpenUrlInDefaultBrowser("https://github.com/gitextensions/gitextensions/wiki/Application-Dependencies#git");

    private void ChangeHomeButton_Click(object? sender, EventArgs e)
    {
        PageHost.SaveAll();
        using FormFixHome form = new();
        form.ShowDialog((TopLevel.GetTopLevel(this) as WinFormsShims.IWin32Window)!);
        PageHost.LoadAll();

        // TODO?: rescan
        // original:
        ////            throw new NotImplementedException(@"
        ////            Save();
        ////            using (FormFixHome frm = new()) frm.ShowDialog(this);
        ////            LoadSettings();
        ////            Rescan_Click(null, null);
        ////            ");
    }
}
