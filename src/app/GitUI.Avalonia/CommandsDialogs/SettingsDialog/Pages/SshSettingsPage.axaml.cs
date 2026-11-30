using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitExtensions.Extensibility.Settings;
using GitUI.Compat;
using Microsoft.Win32;

namespace GitUI.CommandsDialogs.SettingsDialog.Pages;

public sealed partial class SshSettingsPage : SettingsPageWithHeader
{
    public SshSettingsPage()
        : this(EmptyServiceProvider.Instance)
    {
    }

    public SshSettingsPage(IServiceProvider serviceProvider)
        : base(serviceProvider)
    {
        InitializeComponent();
        Text = "SSH";

        OpenSSH.CheckedChanged += OpenSSH_CheckedChanged;
        Putty.CheckedChanged += Putty_CheckedChanged;
        Other.CheckedChanged += Other_CheckedChanged;
        OtherSshBrowse.Click += OtherSshBrowse_Click;
        PlinkBrowse.Click += PuttyBrowse_Click;
        PuttygenBrowse.Click += PuttygenBrowse_Click;
        PageantBrowse.Click += PageantBrowse_Click;
        InitializeComplete();
    }

    public static SettingsPageReference GetPageReference()
        => new SettingsPageReferenceByType(typeof(SshSettingsPage));

    protected override void SettingsToPage()
    {
        PlinkPath.Text = AppSettings.Plink;
        PuttygenPath.Text = AppSettings.Puttygen;
        PageantPath.Text = AppSettings.Pageant;
        AutostartPageant.IsChecked = AppSettings.AutoStartPageant;

        string sshPath = AppSettings.SshPath;
        if (string.IsNullOrEmpty(sshPath))
        {
            OpenSSH.IsChecked = true;
        }
        else if (OperatingSystem.IsWindows() && GitSshHelpers.IsPlink)
        {
            Putty.IsChecked = true;
        }
        else
        {
            OtherSsh.Text = sshPath;
            Other.IsChecked = true;
        }

        EnableSshOptions();
        base.SettingsToPage();
    }

    protected override void PageToSettings()
    {
        AppSettings.Plink = PlinkPath.Text ?? string.Empty;
        AppSettings.Puttygen = PuttygenPath.Text ?? string.Empty;
        AppSettings.Pageant = PageantPath.Text ?? string.Empty;
        AppSettings.AutoStartPageant = AutostartPageant.IsChecked == true;

        string path = OpenSSH.IsChecked == true
            ? string.Empty
            : Putty.IsChecked == true
                ? PlinkPath.Text ?? string.Empty

                // Other.IsChecked
                : OtherSsh.Text ?? string.Empty;

        // Set persistent settings as well as the env var used by Git
        GitSshHelpers.SetGitSshEnvironmentVariable(path);
        AppSettings.SshPath = path;
        base.PageToSettings();
    }

    private void OpenSSH_CheckedChanged(object? sender, EventArgs e)
        => EnableSshOptions();

    private void Putty_CheckedChanged(object? sender, EventArgs e)
    {
        if (Putty.IsChecked == true)
        {
            AutoFindPuttyPaths();
        }

        EnableSshOptions();
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> GetPuttyLocations()
    {
        string? configured = Environment.GetEnvironmentVariable("GITEXT_PUTTY");
        if (!string.IsNullOrEmpty(configured))
        {
            yield return configured;
        }

        string? programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        string? programFilesX86 = Environment.Is64BitOperatingSystem
            ? Environment.GetEnvironmentVariable("ProgramFiles(x86)")
            : null;
        if (!string.IsNullOrEmpty(programFiles))
        {
            yield return Path.Join(programFiles, "PuTTY");
            yield return Path.Join(programFiles, "TortoiseGit", "bin");
            yield return Path.Join(programFiles, "TortoiseSvn", "bin");
        }

        if (!string.IsNullOrEmpty(programFilesX86))
        {
            yield return Path.Join(programFilesX86, "PuTTY");
            yield return Path.Join(programFilesX86, "TortoiseGit", "bin");
            yield return Path.Join(programFilesX86, "TortoiseSvn", "bin");
        }

        // Old(?) uninstaller
        string? registryLocation = GitUI.CommandsDialogs.SettingsDialog.CommonLogic.GetRegistryValue(
            Registry.LocalMachine,
            "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\PuTTY_is1",
            "InstallLocation");
        if (!string.IsNullOrEmpty(registryLocation))
        {
            yield return registryLocation;
        }
    }

    public bool AutoFindPuttyPaths()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return GetPuttyLocations().Any(AutoFindPuttyPathsInDir);
    }

    private bool AutoFindPuttyPathsInDir(string installdir)
    {
        if (string.IsNullOrWhiteSpace(installdir))
        {
            return false;
        }

        if (!File.Exists(PlinkPath.Text))
        {
            string plink = Path.Join(installdir, "plink.exe");
            string tortoisePlink = Path.Join(installdir, "TortoisePlink.exe");
            PlinkPath.Text = File.Exists(plink) ? plink : File.Exists(tortoisePlink) ? tortoisePlink : PlinkPath.Text;
        }

        SetPathIfFound(PuttygenPath, Path.Join(installdir, "puttygen.exe"));
        SetPathIfFound(PageantPath, Path.Join(installdir, "pageant.exe"));
        return File.Exists(PlinkPath.Text)
            && File.Exists(PuttygenPath.Text)
            && File.Exists(PageantPath.Text);

        static void SetPathIfFound(TextBox textBox, string candidate)
        {
            if (!File.Exists(textBox.Text) && File.Exists(candidate))
            {
                textBox.Text = candidate;
            }
        }
    }

    private async Task BrowseExecutableAsync(TextBox target, string title, IReadOnlyList<string> patterns)
    {
        TopLevel? topLevel = TopLevel.GetTopLevel(this);
        string? previousPath = target.Text;
        if (topLevel is null)
        {
            return;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
            Title = title,
            FileTypeFilter =
            [
                new FilePickerFileType("Executable") { Patterns = patterns },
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

        // Avalonia's picker can return after the SSH option, path editor, or owner has changed.
        if (!string.IsNullOrEmpty(path) && target.IsEnabled && target.Text == previousPath
            && ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)))
        {
            target.Text = path;
        }
    }

    private void Other_CheckedChanged(object? sender, EventArgs e)
        => EnableSshOptions();

    private void EnableSshOptions()
    {
        bool useOther = Other.IsChecked == true;
        bool usePutty = Putty.IsChecked == true && OperatingSystem.IsWindows();
        Putty.IsVisible = OperatingSystem.IsWindows();
        groupBox2.IsVisible = usePutty;
        OtherSsh.IsEnabled = useOther;
        OtherSshBrowse.IsEnabled = useOther;
        PlinkPath.IsEnabled = usePutty;
        PuttygenPath.IsEnabled = usePutty;
        PageantPath.IsEnabled = usePutty;
        PlinkBrowse.IsEnabled = usePutty;
        PuttygenBrowse.IsEnabled = usePutty;
        PageantBrowse.IsEnabled = usePutty;
        AutostartPageant.IsEnabled = usePutty;
    }

    private void OtherSshBrowse_Click(object? sender, EventArgs e)
        => ThreadHelper.FileAndForget(() => BrowseExecutableAsync(OtherSsh, "Select SSH client", ["*.exe", "*"]));

    private void PuttyBrowse_Click(object? sender, EventArgs e)
        => ThreadHelper.FileAndForget(() => BrowseExecutableAsync(
            PlinkPath,
            "Select plink",
            ["plink.exe", "tortoisegitplink.exe", "tortoiseplink.exe"]));

    private void PuttygenBrowse_Click(object? sender, EventArgs e)
        => ThreadHelper.FileAndForget(() => BrowseExecutableAsync(PuttygenPath, "Select puttygen", ["puttygen.exe"]));

    private void PageantBrowse_Click(object? sender, EventArgs e)
        => ThreadHelper.FileAndForget(() => BrowseExecutableAsync(PageantPath, "Select pageant", ["pageant.exe"]));
}
