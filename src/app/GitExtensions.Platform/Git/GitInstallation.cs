using GitCommands;
using GitExtensions.Platform.Host;
using Microsoft.Win32;

namespace GitExtensions.Platform.Git;

internal static class GitInstallation
{
    internal static string? GetWindowsInstallDirectory()
        => OperatingSystem.IsWindows() ? AppSettings.GetInstallDir() : null;

    internal static bool UsesWindowsTools => AppPlatform.IsWindows;

    internal static bool CanRegisterInstallation
        => UsesWindowsTools && !AppSettings.IsPortable();

    internal static IEnumerable<string> GetCommandLocations(
        string? possibleNewPath, Func<string?, IEnumerable<string>> getWindowsCommandLocations)
        => OperatingSystem.IsWindows() ? getWindowsCommandLocations(possibleNewPath) : GetPortableCommandLocations(possibleNewPath);

    internal static bool ConfigureGitTools(string? possibleNewPath, Func<string, bool> fileIsInPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            AppSettings.LinuxToolsDir = string.Empty;
            return true;
        }

        string candidate = string.IsNullOrWhiteSpace(possibleNewPath)
            ? AppSettings.LinuxToolsDir
            : possibleNewPath.Trim();
        if (ContainsShell(candidate))
        {
            AppSettings.LinuxToolsDir = candidate;
            return true;
        }

        string gitCommand = AppSettings.GitCommandValue;
        string[] derivedCandidates =
        [
            gitCommand.Replace(@"\cmd\git.exe", @"\usr\bin\", StringComparison.OrdinalIgnoreCase)
                .Replace(@"\cmd\git.cmd", @"\usr\bin\", StringComparison.OrdinalIgnoreCase)
                .Replace(@"\bin\git.exe", @"\usr\bin\", StringComparison.OrdinalIgnoreCase),
            gitCommand.Replace(@"\cmd\git.exe", @"\bin\", StringComparison.OrdinalIgnoreCase)
                .Replace(@"\cmd\git.cmd", @"\bin\", StringComparison.OrdinalIgnoreCase)
                .Replace(@"\bin\git.exe", @"\bin\", StringComparison.OrdinalIgnoreCase),
        ];
        string? detected = derivedCandidates.FirstOrDefault(ContainsShell);
        if (detected is not null)
        {
            AppSettings.LinuxToolsDir = detected;
            return true;
        }

        if (fileIsInPath("sh.exe") || fileIsInPath("sh"))
        {
            AppSettings.LinuxToolsDir = string.Empty;
            return true;
        }

        return false;

        static bool ContainsShell(string path)
            => Directory.Exists(path)
                && (File.Exists(Path.Join(path, "sh.exe")) || File.Exists(Path.Join(path, "sh")));
    }

    internal static IEnumerable<string> GetGitLocations(Action reportAccessError)
    {
        if (!OperatingSystem.IsWindows())
        {
            yield break;
        }

        string? envVariable = Environment.GetEnvironmentVariable("GITEXT_GIT");
        if (!string.IsNullOrEmpty(envVariable))
        {
            yield return envVariable;
        }

        yield return
            WindowsRegistry.ReadString(Registry.LocalMachine,
                             "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Git_is1", "InstallLocation", reportAccessError);
        string? programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        string? programFilesX86 = null;
        if (IntPtr.Size == 8
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432")))
        {
            programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        }

        if (programFiles is not null)
        {
            yield return programFiles + @"\Git\";
        }

        if (programFilesX86 is not null)
        {
            yield return programFilesX86 + @"\Git\";
        }

        if (programFiles is not null)
        {
            yield return programFiles + @"\msysgit\";
        }

        if (programFilesX86 is not null)
        {
            yield return programFilesX86 + @"\msysgit\";
        }

        yield return @"C:\msysgit\";

        yield return @"C:\cygwin\";
        yield return Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Git\\");
    }

    internal static IEnumerable<string> GetWindowsCommandLocations(string? possibleNewPath, Func<IEnumerable<string>> getGitLocations)
    {
        if (File.Exists(possibleNewPath))
        {
            yield return possibleNewPath!;
        }

        if (File.Exists(AppSettings.GitCommandValue))
        {
            yield return AppSettings.GitCommandValue;
        }

        foreach (string path in getGitLocations())
        {
            if (Directory.Exists(path + @"bin\"))
            {
                yield return path + @"bin\git.exe";
            }
        }

        foreach (string path in getGitLocations())
        {
            if (Directory.Exists(path + @"cmd\"))
            {
                yield return path + @"cmd\git.exe";
                yield return path + @"cmd\git.cmd";
            }
        }

        yield return "git";
        yield return "git.cmd";
    }

    // Cross-platform constraint: accept the configured executable or Git on PATH on Unix.
    private static IEnumerable<string> GetPortableCommandLocations(string? possibleNewPath)
    {
        if (!string.IsNullOrWhiteSpace(possibleNewPath))
        {
            yield return possibleNewPath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(AppSettings.GitCommandValue))
        {
            yield return AppSettings.GitCommandValue;
        }

        yield return "git";
    }
}
