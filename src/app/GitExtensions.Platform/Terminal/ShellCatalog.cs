using GitCommands;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Terminal;

/// <summary>
///  Locates the configured console shells and formats their startup commands.
/// </summary>
public static class ShellCatalog
{
    internal static string? SystemTerminalLabel => AppPlatform.IsWindows ? null : "System terminal";

    internal static (string Name, string? Path, string? CommandLine) LocateBash(string gitBashExe, string bashExe, string posixShellExe)
    {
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

    internal static string GetDefaultPowerShellExecutable() => OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh";

    internal static string GetCommandPrompt() => Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";

    internal static bool IsPlainShellAvailable() => OperatingSystem.IsWindows() || File.Exists(GetPlainShellExecutable());

    internal static (string Executable, string Arguments, Dictionary<string, string> Environment) GetPlainShell()
        => OperatingSystem.IsWindows()
            ? (GetCommandPrompt(), "/D /Q", [])
            : (GetPlainShellExecutable(), "-i", new Dictionary<string, string> { ["TERM"] = "dumb" });

    internal static string GetPlainChangeDirectoryCommand(string path)
        => (OperatingSystem.IsWindows() ? $"cd /d \"{path}\"" : $"cd {PlatformToolLocator.QuoteShell(path)}") + Environment.NewLine;

    internal static string FormatEnvironmentVariable(string name) => OperatingSystem.IsWindows() ? $"%{name}%" : $"${name}";

    internal static string GetBashChangeDirCommand(string path)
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

        return string.Empty;
    }

    internal static string ReplaceRepoPathQuotes(string command)
    {
        if (!OperatingSystem.IsWindows() || !command.EndsWith('\''))
        {
            return command;
        }

        int quoteIndex = command.IndexOf('\'');
        return quoteIndex < 0 ? command : @$"{command[..quoteIndex]}""{command[(quoteIndex + 1)..^1]}""";
    }

    private static string GetPlainShellExecutable()
    {
        string? shell = Environment.GetEnvironmentVariable("SHELL");
        return !string.IsNullOrWhiteSpace(shell) && File.Exists(shell) ? shell : "/bin/sh";
    }
}
