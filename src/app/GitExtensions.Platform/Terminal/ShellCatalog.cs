using GitCommands;

namespace GitExtensions.Platform.Terminal;

/// <summary>
///  Locates the configured console shells and formats their startup commands.
/// </summary>
public static class ShellCatalog
{
    internal static (string Name, string? Path, string? CommandLine) LocateBash()
    {
        const string gitBashExe = "git-bash.exe"; // Bash with git in the path, should generally be in the git dir
        const string bashExe = "bash.exe"; // Fallback to generic bash, should generally be in the git bin dir
        const string posixShellExe = "sh.exe"; // Fallback to SH
        string gitBashExecutable = AppPlatform.IsWindows ? gitBashExe : "bash";
        string[] shellExecutableNames = AppPlatform.IsWindows ? [bashExe, posixShellExe] : ["bash", "sh"];

        string? exePath = PathUtil.TryFindShellPath(gitBashExecutable, out string? gitBashPath) ? gitBashPath : null;
        string? exeName = exePath is null ? null : gitBashExecutable;

        // Try to find bash or sh below to set ExecutableCommandLine, as git-bash.exe cannot be connected to the built-in console.
        foreach (string shellExecutableName in shellExecutableNames)
        {
            if (PathUtil.TryFindShellPath(shellExecutableName, out string? path))
            {
                return (exeName ?? shellExecutableName, exePath ?? path, $"{path.Quote()} --login -i");
            }
        }

        return (exeName ?? gitBashExecutable, exePath, null);
    }

    internal static (string Name, string? Path, string? CommandLine) Locate(string name, bool windowsOnly = false)
    {
        string fileName = AppPlatform.IsWindows || windowsOnly ? name + ".exe" : name;
        return PathUtil.TryFindShellPath(fileName, out string? path) ? (fileName, path, path.Quote()) : (fileName, null, null);
    }

    internal static string GetFallbackCommandLine()
        => AppPlatform.IsWindows ? "cmd.exe" : Environment.GetEnvironmentVariable("SHELL") ?? "/bin/sh";

    internal static string GetBashChangeDirCommand(string path)
    {
        try
        {
            DirectoryInfo directoryInfo = new(path);
            if (directoryInfo.Exists)
            {
                // Cross-platform constraint: only Git Bash requires conversion from a Windows drive path.
                string posixPath = AppPlatform.IsWindows
                    ? "/" + directoryInfo.FullName.ToPosixPath().Remove(1, 1)
                    : directoryInfo.FullName;
                return $"cd {posixPath.QuoteNE()}";
            }
        }
        catch
        {
            // no-op
        }

        return string.Empty;
    }
}
