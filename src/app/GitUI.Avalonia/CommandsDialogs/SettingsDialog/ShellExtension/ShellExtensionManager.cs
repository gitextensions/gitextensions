using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Desktop;

namespace GitUI.CommandsDialogs.SettingsDialog.ShellExtension;

public static class ShellExtensionManager
{
    internal const string GitExtensionsShellEx32Name = "GitExtensionsShellEx32.dll";
    internal const string GitExtensionsShellEx64Name = "GitExtensionsShellEx64.dll";

    /// <summary>
        ///  Checks if the shell extension files are found at the known location.
        /// </summary>
        /// <returns><see langword="true"/> the extension files are found at the known location; otherwise <see langword="false"/>.</returns>
    public static bool FilesExist()
    {
        string path32 = FindFileInBinFolders(GitExtensionsShellEx32Name);
        string path64 = FindFileInBinFolders(GitExtensionsShellEx64Name);
        return !(string.IsNullOrEmpty(path32)
                 || (Environment.Is64BitOperatingSystem && string.IsNullOrEmpty(path64)));
    }

    /// <summary>
        ///  Checks if the shell extension is properly registered in the system.
        /// </summary>
        /// <returns><see langword="true"/> if the extension is registered; otherwise <see langword="false"/>.</returns>
    public static bool IsRegistered()
        => WindowsShellRegistration.IsRegistered(CommonLogic.ReportRegistryAccessError);

    /// <summary>
        /// Register shell extensions
        /// </summary>
        /// <exception cref="FileNotFoundException">If at least one necessary for registration file wasn't found</exception>
        /// <exception cref="Win32Exception">If user canceled elevation dialog (when ex.NativeErrorCode == 1223)</exception>
        /// <exception cref="Exception">Other potential error</exception>
    public static void Register()
    {
        AppSettings.SetInstallDir(AppSettings.GetGitExtensionsDirectory()!);
        RunRegSvrForShellExtensionDlls("/s {0}");
    }

    /// <summary>
        /// Unregister shell extensions
        /// </summary>
        /// <exception cref="FileNotFoundException">If at least one necessary for registration file wasn't found</exception>
        /// <exception cref="Win32Exception">If user canceled elevation dialog (when ex.NativeErrorCode == 1223)</exception>
        /// <exception cref="Exception">Other potential error</exception>
    public static void Unregister()
        => RunRegSvrForShellExtensionDlls("/s /u {0}");

    private static void RunRegSvrForShellExtensionDlls(string argumentsPattern)
        => RunRegSvrForShellExtensionDlls(argumentsPattern, FindFileInBinFolders, Process.Start);

    // parity-scaffolding: observe the registration request in tests without changing shell registration.
    private static void RunRegSvrForShellExtensionDlls(
        string argumentsPattern,
        Func<string, string> findFile,
        Func<ProcessStartInfo, Process?> start)
    {
        if (Environment.Is64BitOperatingSystem)
        {
            RunRegSvrForSingleDll(GitExtensionsShellEx64Name, argumentsPattern);
        }

        RunRegSvrForSingleDll(GitExtensionsShellEx32Name, argumentsPattern);

        void RunRegSvrForSingleDll(string dllName, string argumentsPattern)
        {
            try
            {
                string path = findFile(dllName);
                if (string.IsNullOrEmpty(path))
                {
                    throw new FileNotFoundException(null, dllName);
                }

                string arguments = string.Format(argumentsPattern, path.Quote());
                ProcessStartInfo processStartInfo = new()
                {
                    FileName = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.System),
                        "regsvr32.exe"),
                    Arguments = arguments,
                    Verb = "RunAs",
                    UseShellExecute = true,
                };
                using Process? process = start(processStartInfo);
                process?.WaitForExit();
                if (process?.ExitCode is not 0)
                {
                    throw new ExternalOperationException(
                        processStartInfo.FileName,
                        processStartInfo.Arguments,
                        exitCode: process?.ExitCode);
                }
            }
            catch (ExternalOperationException exception)
            {
                throw new UserExternalOperationException(context: null!, exception);
            }
            catch (Exception exception)
            {
                throw new UserExternalOperationException(exception);
            }
        }
    }

    private static string FindFileInBinFolders(string fileName)
    {
        foreach (string binDirectory in GetBinDirectories())
        {
            string filePath = Path.Join(binDirectory, fileName);
            if (File.Exists(filePath))
            {
                return filePath;
            }
        }

        return string.Empty;

        static IEnumerable<string> GetBinDirectories()
        {
            string? installDir = AppSettings.GetInstallDir();
            if (!string.IsNullOrEmpty(installDir))
            {
                yield return installDir;
            }

            string? assemblyPath = Assembly.GetAssembly(typeof(ShellExtensionManager))?.Location;
            string? assemblyDirectory = Path.GetDirectoryName(assemblyPath);
            if (!string.IsNullOrEmpty(assemblyDirectory))
            {
                yield return assemblyDirectory;
            }
        }
    }
}
