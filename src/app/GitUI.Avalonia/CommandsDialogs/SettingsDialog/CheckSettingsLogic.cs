using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform.Git;

namespace GitUI.CommandsDialogs.SettingsDialog;

/// <summary>Portable settings validation used by settings pages as they are ported.</summary>
public class CheckSettingsLogic
{
    public readonly CommonLogic CommonLogic;
    private IGitModule? Module => CommonLogic.Module;

    public CheckSettingsLogic(CommonLogic commonLogic)
    {
        CommonLogic = commonLogic;
    }

    public bool AutoSolveAllSettings()
    {
        bool valid = SolveGitCommand();
        valid = SolveLinuxToolsDir() && valid;
        valid = SolveGitExtensionsDir() && valid;
        valid = SolveEditor(CommonLogic) && valid;
        CommonLogic.GitConfigSettingsSet.Save();
        CommonLogic.DistributedSettingsSet.Save();
        return valid;
    }

    public static bool SolveEditor(CommonLogic commonLogic)
    {
        if (string.IsNullOrEmpty(commonLogic.GetGlobalEditor()))
        {
            GitProcessEnvironment.SetAmbientEditor(EditorHelper.GetBuiltInEditorCommand());
        }

        return true;
    }

    public static bool SolveLinuxToolsDir(string? possibleNewPath = null)
        => GitInstallation.ConfigureGitTools(possibleNewPath, CheckIfFileIsInPath);

    private static IEnumerable<string> GetGitLocations()
    {
        // cygwin has old git version on windows and bash has a lot of bugs
        return GitInstallation.GetGitLocations(CommonLogic.ReportRegistryAccessError);
    }

    public static bool SolveGitExtensionsDir()
        => SolveGitExtensionsDir(
            AppContext.BaseDirectory,
            GitInstallation.GetWindowsInstallDirectory,
            AppSettings.SetInstallDir,
            portableWindows: GitInstallation.IsPortableWindows());

    internal static bool SolveGitExtensionsDir(
        string appDirectory, Func<string?> getInstallDirectory, Action<string> setInstallDirectory, bool portableWindows)
    {
        string directory = Path.TrimEndingDirectorySeparator(appDirectory);
        if (!Directory.Exists(directory))
        {
            return false;
        }

        // The Windows install setting is shared with the side-by-side WinForms app.
        if (!portableWindows && !IsExistingWinFormsInstallDirectory(getInstallDirectory()))
        {
            setInstallDirectory(directory);
        }

        return true;
    }

    internal static bool IsExistingWinFormsInstallDirectory(string? directory)
        => !string.IsNullOrEmpty(directory) && File.Exists(Path.Join(directory, "GitExtensions.exe"));

    public static bool SolveGitCommand(string? possibleNewPath = null)
    {
        IEnumerable<string> candidates = GitInstallation.GetCommandLocations(possibleNewPath, GetWindowsCommandLocations);

        foreach (string command in candidates)
        {
            try
            {
                // Use cached version if possible
                if (AppSettings.GitCommand == command && GitVersion.Current?.IsUnknown is false)
                {
                    return true;
                }

                if (!string.IsNullOrEmpty(new Executable(command).GetOutput(arguments: "--version")))
                {
                    AppSettings.GitCommandValue = command;
                    return true;
                }
            }
            catch (Exception)
            {
                // Ignore exception, we are trying to find a way to execute git
            }
        }

        return false;
    }

    public static bool CheckIfFileIsInPath(string fileName)
        => PathUtil.TryFindFullPath(fileName, out _);

    public bool CanFindGitCmd()
    {
        return !string.IsNullOrEmpty(Module?.GitExecutable.GetOutput(arguments: "--version"));
    }

    private static IEnumerable<string> GetWindowsCommandLocations(string? possibleNewPath)
        => GitInstallation.GetWindowsCommandLocations(possibleNewPath, GetGitLocations);
}
