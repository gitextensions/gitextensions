using System.Text;
using GitCommands;
using GitExtensions.Platform.Git;
using Porta.Pty;

namespace GitExtensions.Platform.Terminal;

internal static class EmbeddedShellProcess
{
    private const string Cmd = "cmd";

    internal static bool IsAvailable => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
        || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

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

    internal static PtyOptions CreateCommandOptions(
        string command, string arguments, string workDir, int cols, int rows, Dictionary<string, string> environment)
    {
        bool windows = OperatingSystem.IsWindows();
        return new PtyOptions
        {
            App = command,
            CommandLine = windows ? [arguments] : ParseArguments(arguments),
            VerbatimCommandLine = windows,
            Cwd = string.IsNullOrEmpty(workDir) ? Environment.CurrentDirectory : Path.GetFullPath(workDir),
            Cols = cols,
            Rows = rows,
            UseAsyncIo = true,
            Environment = environment,
        };
    }

    internal static string? GetChangeDirCommand(string shell, string path, string windowsClearInput)
    {
        // Clear the interactive input line at the prompt before submitting the repository path.
        return shell switch
        {
            "bash" => $"\u0001\u000bcd -- $'{BashPath(path).Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n")}'\r",
            Cmd => GetCmdDirectoryCommand(path, windowsClearInput),
            "powershell" => $"{(OperatingSystem.IsWindows() ? windowsClearInput : "\u0001\u000b")}Set-Location -LiteralPath ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(path))}')))\r",
            "sh" when !path.Contains('\r') && !path.Contains('\n') => $"\u0015cd '{path.Replace("'", "'\"'\"'")}'\r",
            _ => null,
        };
    }

    // Git Bash foreground jobs receive ETX, including when ConPTY advertises Win32 key records.
    internal static string? GetBashInterruptInput(bool win32InputMode)
        => OperatingSystem.IsWindows() && win32InputMode ? "\u0003" : null;

    // ProcessStartInfo uses Windows-style quoting on Unix, where Porta requires the separate arguments.
    private static string[] ParseArguments(string arguments)
    {
        List<string> result = [];
        StringBuilder argument = new();
        bool inQuotes = false;
        bool started = false;
        int backslashes = 0;

        for (int index = 0; index < arguments.Length; index++)
        {
            char current = arguments[index];
            if (current == '\\')
            {
                started = true;
                backslashes++;
                continue;
            }

            if (current == '"')
            {
                started = true;
                argument.Append('\\', backslashes / 2);
                if (backslashes % 2 != 0)
                {
                    argument.Append('"');
                }
                else if (inQuotes && index + 1 < arguments.Length && arguments[index + 1] == '"')
                {
                    argument.Append('"');
                    index++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                backslashes = 0;
                continue;
            }

            argument.Append('\\', backslashes);
            backslashes = 0;
            if (!inQuotes && current is ' ' or '\t')
            {
                if (started)
                {
                    result.Add(argument.ToString());
                    argument.Clear();
                    started = false;
                }
            }
            else
            {
                argument.Append(current);
                started = true;
            }
        }

        if (started)
        {
            argument.Append('\\', backslashes);
            result.Add(argument.ToString());
        }

        return [.. result];
    }

    private static (string Shell, DirectoryInfo? StartupDirectory, PtyOptions Options) CreateCmd(PtyOptions options)
    {
        options.App = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        options.CommandLine = ["/D", "/Q", "/V:OFF"];
        options.Environment["PROMPT"] = "$E]133;A$E\\$P$G $E]133;B$E\\";
        return (Cmd, null, options);
    }

    private static string GetCmdDirectoryCommand(string path, string windowsClearInput)
    {
        if (!path.Contains('%'))
        {
            return $"{windowsClearInput}cd /d \"{path}\"\r";
        }

        // SET /P reads the path before cmd can expand any percent-delimited names in it.
        string variable = $"_GITEXTENSIONS_CWD_{Guid.NewGuid():N}";
        return $"{windowsClearInput}set /p \"{variable}=\" <CON\r{path}\rcd /d \"%{variable}%\" & set \"{variable}=\"\r";
    }
}
