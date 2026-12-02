using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using GitCommands;
using GitCommands.Git;
using GitCommands.Utils;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Compat;
using GitUI.HelperDialogs;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public partial class FormCleanupRepository : GitModuleForm
{
    private readonly TranslationString _reallyCleanupQuestion =
        new("Are you sure you want to cleanup the repository?");
    private readonly TranslationString _reallyCleanupQuestionCaption = new("Cleanup");

    // The native confirmation and process can dispatch another action while the cleanup is active.
    private bool _cleanupInProgress;
    private long _pathPickerVersion;

    // parity-scaffolding: Avalonia's view inventory and designer require a parameterless constructor.
    public FormCleanupRepository()
    {
        InitializeComponent();
        InitializeComplete();
    }

    public FormCleanupRepository(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        Preview.Click += Preview_Click;
        AddInclusivePath.Click += AddIncludePath_Click;
        Cleanup.Click += Cleanup_Click;
        _NO_TRANSLATE_Close.Click += Close_Click;
        checkBoxIncludePathFilter.IsCheckedChanged += checkBoxPathFilter_CheckedChanged;
        checkBoxExcludePathFilter.IsCheckedChanged += checkBoxExcludePathFilter_CheckedChanged;
        AddExclusivePath.Click += AddExcludePath_Click;
        textBoxIncludePaths.PropertyChanged += PathTextChanged;
        textBoxExcludePaths.PropertyChanged += PathTextChanged;
        InitializeComplete();
        PreviewOutput.IsReadOnly = true;

        checkBoxPathFilter_CheckedChanged(this, EventArgs.Empty);
        checkBoxExcludePathFilter_CheckedChanged(this, EventArgs.Empty);
    }

    public void SetPathArgument(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            checkBoxExcludePathFilter.IsChecked = false;
            textBoxExcludePaths.Text = "";

            checkBoxIncludePathFilter.IsChecked = false;
            textBoxIncludePaths.Text = "";
        }
        else
        {
            checkBoxExcludePathFilter.IsChecked = true;
            textBoxExcludePaths.Text = path;

            checkBoxIncludePathFilter.IsChecked = true;
            textBoxIncludePaths.Text = path;
        }
    }

    private void CleanUp(bool dryRun)
    {
        if (!IsVisible || _cleanupInProgress)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        string? includePathArgument = GetInclusivePathArgumentFromGui();
        string? excludePathArguments = GetExclusivePathArgumentFromGui();
        CleanMode mode = GetCleanMode();
        bool directories = RemoveDirectories.IsChecked == true;
        bool cleanSubmodules = CleanSubmodules.IsChecked == true;
        ArgumentString cleanUpCmd = Commands.Clean(mode, dryRun, directories, paths: includePathArgument, excludes: excludePathArguments);

        _cleanupInProgress = true;
        _pathPickerVersion++;
        try
        {
            if (!dryRun
                && MessageBoxes.Show(this, _reallyCleanupQuestion.Text, _reallyCleanupQuestionCaption.Text, WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) != WinFormsShims.DialogResult.Yes)
            {
                return;
            }

            if (!OwnsCleanup())
            {
                return;
            }

            bool cleanSucceeded = FormProcess.ShowDialog(this, commands, arguments: cleanUpCmd, module.WorkingDir, input: null, useDialogSettings: true, out string cmdOutput);
            if (!OwnsCleanup())
            {
                return;
            }

            PreviewOutput.Text = EnvUtils.ReplaceLinuxNewLinesDependingOnPlatform(cmdOutput);

            // Continue into submodules only after the repository command reports success.
            if (cleanSucceeded && cleanSubmodules)
            {
                ArgumentString cleanSubmodulesCmd = Commands.CleanSubmodules(mode, dryRun, directories, paths: includePathArgument);
                cmdOutput = FormProcess.ReadDialog(this, commands, arguments: cleanSubmodulesCmd, module.WorkingDir, input: null, useDialogSettings: true);
                if (OwnsCleanup())
                {
                    PreviewOutput.Text += EnvUtils.ReplaceLinuxNewLinesDependingOnPlatform(cmdOutput);
                }
            }
        }
        finally
        {
            _cleanupInProgress = false;
        }

        bool OwnsCleanup() => IsVisible && ReferenceEquals(Module, module);
    }

    private void Preview_Click(object? sender, EventArgs e)
    {
        CleanUp(dryRun: true);
    }

    private void Cleanup_Click(object? sender, EventArgs e)
    {
        CleanUp(dryRun: false);
    }

    private CleanMode GetCleanMode()
    {
        if (RemoveAll.IsChecked == true)
        {
            return CleanMode.All;
        }

        if (RemoveNonIgnored.IsChecked == true)
        {
            return CleanMode.OnlyNonIgnored;
        }

        if (RemoveIgnored.IsChecked == true)
        {
            return CleanMode.OnlyIgnored;
        }

        throw new NotSupportedException($"Unknown value for {nameof(CleanMode)}.");
    }

    private string? GetInclusivePathArgumentFromGui()
    {
        if (checkBoxIncludePathFilter.IsChecked != true)
        {
            return null;
        }

        // 1. get all lines from text box which are not empty
        // 2. wrap lines with ""
        // 3. join together with space as separator
        return string.Join(" ", Lines(textBoxIncludePaths).Where(p => !string.IsNullOrEmpty(p)).Select(p => $"\"{p}\""));
    }

    private string? GetExclusivePathArgumentFromGui()
    {
        if (checkBoxExcludePathFilter.IsChecked != true)
        {
            return null;
        }

        // 1. get all lines from text box which are not empty
        // 2. Prepend lines with '--exclude='
        // 3. Replace whitespace with '?' and convert to POSIX path
        // 4. join together with space as separator
        return string.Join(" ", Lines(textBoxExcludePaths).Where(p => !string.IsNullOrEmpty(p)).Select(p => $"--exclude={p.Replace(" ", "?")}".ToPosixPath()));
    }

    private void Close_Click(object? sender, EventArgs e)
    {
        Close();
    }

    private void checkBoxPathFilter_CheckedChanged(object? sender, EventArgs e)
    {
        _pathPickerVersion++;
        bool filterByPath = checkBoxIncludePathFilter.IsChecked == true;
        textBoxIncludePaths.IsEnabled = filterByPath;
        labelPathHintInclude.IsVisible = filterByPath;
    }

    private void checkBoxExcludePathFilter_CheckedChanged(object? sender, EventArgs e)
    {
        _pathPickerVersion++;
        bool filterByPath = checkBoxExcludePathFilter.IsChecked == true;
        textBoxExcludePaths.IsEnabled = filterByPath;
        labelPathHintExclude.IsVisible = filterByPath;
    }

    private void AddIncludePath_Click(object? sender, EventArgs e)
    {
        string? path = RequestUserFolderPath();

        if (path is not null)
        {
            textBoxIncludePaths.Text += path;
        }
    }

    private void AddExcludePath_Click(object? sender, EventArgs e)
    {
        string workingDirectory = Module.WorkingDir;
        string? path = RequestUserFilePath();

        if (path is not null)
        {
            path = path.Replace(workingDirectory, "");
            textBoxExcludePaths.Text += path;
        }
    }

    private string? RequestUserFolderPath()
    {
        if (!IsVisible || _cleanupInProgress)
        {
            return null;
        }

        long version = ++_pathPickerVersion;
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IXdgDesktopPortal portal = commands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!PortalPickerGuard.IsAvailable(portal) || !OwnsPathPicker(version, module))
        {
            return null;
        }

        FolderPickerOpenOptions options = new()
        {
            AllowMultiple = false,
        };
        if (Directory.Exists(module.WorkingDir))
        {
            options.SuggestedStartLocation = DispatcherPump.Wait(() => StorageProvider.TryGetFolderFromPathAsync(module.WorkingDir));
        }

        if (!OwnsPathPicker(version, module))
        {
            return null;
        }

        IReadOnlyList<IStorageFolder> folders = DispatcherPump.Wait(() =>
            PortalPickerGuard.OpenFolderPickerAsync(StorageProvider, options, portal, OperatingSystem.IsLinux));
        string? selectedPath = folders.FirstOrDefault()?.TryGetLocalPath();

        string? subFoldersToClean;
        if (!OwnsPathPicker(version, module)
            || string.IsNullOrEmpty(selectedPath)
            || !(subFoldersToClean = selectedPath).StartsWith(module.WorkingDir)
            || !Directory.Exists(subFoldersToClean)
            || subFoldersToClean.Equals(PathUtil.RemoveTrailingPathSeparator(module.WorkingDirGitDir)))
        {
            return null;
        }

        checkBoxIncludePathFilter.IsChecked = true;
        textBoxIncludePaths.IsEnabled = true;
        if (textBoxIncludePaths.Text?.Length is not (null or 0))
        {
            textBoxIncludePaths.Text += Environment.NewLine;
        }

        string userPath = string.Join(Environment.NewLine, subFoldersToClean);
        return userPath;
    }

    private string? RequestUserFilePath()
    {
        if (!IsVisible || _cleanupInProgress)
        {
            return null;
        }

        long version = ++_pathPickerVersion;
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        IXdgDesktopPortal portal = commands.GetService(typeof(IXdgDesktopPortal)) as IXdgDesktopPortal ?? new XdgDesktopPortal();
        if (!PortalPickerGuard.IsAvailable(portal) || !OwnsPathPicker(version, module))
        {
            return null;
        }

        FilePickerOpenOptions options = new()
        {
            AllowMultiple = false,
        };
        if (Directory.Exists(module.WorkingDir))
        {
            options.SuggestedStartLocation = DispatcherPump.Wait(() => StorageProvider.TryGetFolderFromPathAsync(module.WorkingDir));
        }

        if (!OwnsPathPicker(version, module))
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = DispatcherPump.Wait(() =>
            PortalPickerGuard.OpenFilePickerAsync(StorageProvider, options, portal, OperatingSystem.IsLinux));
        string? selectedPath = files.FirstOrDefault()?.TryGetLocalPath();

        string? fileToExclude;
        if (!OwnsPathPicker(version, module)
            || string.IsNullOrEmpty(selectedPath)
            || !(fileToExclude = selectedPath).StartsWith(module.WorkingDir))
        {
            return null;
        }

        checkBoxExcludePathFilter.IsChecked = true;
        textBoxExcludePaths.IsEnabled = true;

        if (textBoxExcludePaths.Text?.Length is not (null or 0))
        {
            textBoxExcludePaths.Text += Environment.NewLine;
        }

        string userPath = string.Join(Environment.NewLine, fileToExclude);
        return userPath;
    }

    private bool OwnsPathPicker(long version, IGitModule module)
        => IsVisible && version == _pathPickerVersion && ReferenceEquals(Module, module);

    // The native property event records an edit before the picker returns.
    private void PathTextChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == TextBox.TextProperty)
        {
            _pathPickerVersion++;
        }
    }

    // WinForms TextBox.Lines has no Avalonia equivalent; split the text on newline boundaries.
    private static string[] Lines(TextBox textBox)
        => (textBox.Text ?? "").Replace("\r\n", "\n").Split('\n');
}
