using GitCommands;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Terminal;
using Porta.Pty;

namespace GitUI.ConsoleEmulation.Embedded;

internal static class EmbeddedShellProcess
{
    private const string Cmd = "cmd";

    internal static async Task<(string Shell, DirectoryInfo? StartupDirectory, PtyOptions Options)> CreateAsync(string workDir, int cols, int rows, CancellationToken cancellationToken)
    {
        PtyOptions options = new()
        {
            App = string.Empty,
            Cols = cols,
            Rows = rows,
            Cwd = workDir,
            UseAsyncIo = true,
            Environment = new Dictionary<string, string>
            {
                ["TERM"] = "xterm-256color",
                ["COLORTERM"] = "truecolor",
            },
        };

        GitProcessEnvironment.RestorePtyEnvironment(options.Environment);

        string? gitDirectory = Path.GetDirectoryName(AppSettings.GitCommandValue);
        if (!string.IsNullOrEmpty(gitDirectory))
        {
            options.Environment["PATH"] = gitDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        string? selected = AppSettings.ConEmuTerminal;
        if (selected is "pwsh" or "powershell" && ShellCatalog.Locate(selected).Path is { } powershell)
        {
            options.App = powershell;
            options.CommandLine = ["-NoLogo", "-NoExit", "-Command", ShellStartup.PowerShellStartup];
            return ("powershell", null, options);
        }

        if (OperatingSystem.IsWindows() && string.Equals(selected, Cmd, StringComparison.OrdinalIgnoreCase))
        {
            return CreateCmd(options);
        }

        if (PathUtil.TryFindShellPath(OperatingSystem.IsWindows() ? "bash.exe" : "bash", out string? bash))
        {
            DirectoryInfo scriptDirectory = Directory.CreateTempSubdirectory("gitextensions-console-");
            try
            {
                string scriptPath = Path.Combine(scriptDirectory.FullName, "bashrc");
                await File.WriteAllTextAsync(scriptPath, ShellStartup.BashStartup.ReplaceLineEndings("\n"), cancellationToken);
                options.App = bash;
                options.CommandLine = ["--rcfile", BashPath(scriptPath), "-i"];
                if (OperatingSystem.IsWindows())
                {
                    options.Environment["CHERE_INVOKING"] = "1";
                    options.Environment["MSYSTEM"] = "MINGW64";
                }

                return ("bash", scriptDirectory, options);
            }
            catch
            {
                scriptDirectory.Delete(recursive: true);
                throw;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            return CreateCmd(options);
        }

        options.App = "/bin/sh";
        options.CommandLine = ["-i"];
        options.Environment["PS1"] = "\u001b]133;A\a$PWD $ \u001b]133;B\a";
        return ("sh", null, options);
    }

    internal static string BashPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        string result = path.Replace('\\', '/');
        return result.Length > 1 && result[1] == ':' ? "/" + result.Remove(1, 1) : result;
    }

    private static (string Shell, DirectoryInfo? StartupDirectory, PtyOptions Options) CreateCmd(PtyOptions options)
    {
        options.App = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        options.CommandLine = ["/D", "/Q", "/V:OFF"];
        options.Environment["PROMPT"] = "$E]133;A$E\\$P$G $E]133;B$E\\";
        return (Cmd, null, options);
    }
}
