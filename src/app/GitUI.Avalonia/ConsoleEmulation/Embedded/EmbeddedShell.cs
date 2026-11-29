using System.Text;
using GitCommands;
using GitUI.Shells;
using Porta.Pty;
using XTerm.Input;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedShell(string shell, DirectoryInfo? startupDirectory = null) : IDisposable
{
    private const string Cmd = "cmd";

    internal const string BashStartup = """
        if [[ -n $MSYSTEM ]]; then
          # Git for Windows normally starts a login shell and sets up its PATH in /etc/profile.
          [[ ! -r /etc/profile ]] || . /etc/profile
          for profile in ~/.bash_profile ~/.bash_login ~/.profile; do
            if [[ -r $profile ]]; then
              . "$profile"
              break
            fi
          done
        elif [[ -r ~/.bashrc ]]; then
          . ~/.bashrc
        fi
        # Readline's visible bell sends reverse-video sequences. Let the embedded terminal handle BEL instead.
        if [[ $(bind -v) == *'set bell-style visible'* ]]; then
          bind 'set bell-style audible'
        fi
        # Put the terminal markers after the user's prompt hooks, which may replace PS1.
        __gitextensions_prompt_markers() {
          local previous_status=$?
          local start='\[\e]133;A\a\]' end='\[\e]133;B\a\]'
          if [[ $PS1 != "$start"*"$end" ]]; then
            PS1="$start$PS1$end"
          fi
          return "$previous_status"
        }
        __gitextensions_prompt_markers || :
        if [[ $(declare -p PROMPT_COMMAND 2>/dev/null) == 'declare -a '* ]]; then
          PROMPT_COMMAND+=(__gitextensions_prompt_markers)
        elif [[ -n ${PROMPT_COMMAND-} ]]; then
          PROMPT_COMMAND+=$'\n__gitextensions_prompt_markers'
        else
          PROMPT_COMMAND=__gitextensions_prompt_markers
        fi
        PS0=$'\e]133;C\a'"${PS0-}"
        """;

    internal const string PowerShellStartup = """
        $global:__gitextensions_original_prompt = $function:prompt
        function global:prompt {
          $esc = [char]27
          "${esc}]133;A${esc}\" + (& $global:__gitextensions_original_prompt) + "${esc}]133;B${esc}\"
        }
        """;

    private static readonly string _clearWindowsInput = Win32InputGenerator.GenerateKeyPress(
        virtualKeyCode: 0x1b, scanCode: 1, unicodeChar: '\u001b', Win32InputGenerator.ControlKeyState.None);

    internal bool IsBash => shell == BashShell.ShellName;

    internal static async Task<(EmbeddedShell Shell, PtyOptions Options)> CreateAsync(string workDir, int cols, int rows, CancellationToken cancellationToken)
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

        string? gitDirectory = Path.GetDirectoryName(AppSettings.GitCommandValue);
        if (!string.IsNullOrEmpty(gitDirectory))
        {
            options.Environment["PATH"] = gitDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        string? selected = AppSettings.ConEmuTerminal;
        IShellDescriptor descriptor = new ShellProvider().GetShell(selected);
        if (descriptor is PwshShell or PowerShellShell && descriptor.ExecutablePath is { } powershell)
        {
            options.App = powershell;
            options.CommandLine = ["-NoLogo", "-NoExit", "-Command", PowerShellStartup];
            return (new EmbeddedShell("powershell"), options);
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
                await File.WriteAllTextAsync(scriptPath, BashStartup.ReplaceLineEndings("\n"), cancellationToken);
                options.App = bash;
                options.CommandLine = ["--rcfile", BashPath(scriptPath), "-i"];
                if (OperatingSystem.IsWindows())
                {
                    options.Environment["CHERE_INVOKING"] = "1";
                    options.Environment["MSYSTEM"] = "MINGW64";
                }

                return (new EmbeddedShell(BashShell.ShellName, scriptDirectory), options);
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
        return (new EmbeddedShell("sh"), options);
    }

    internal string? GetChangeDirCommand(string path)
    {
        // Clear the interactive input line at the prompt before submitting the repository path.
        return shell switch
        {
            BashShell.ShellName => $"\u0001\u000bcd -- $'{BashPath(path).Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n")}'\r",
            Cmd => GetCmdDirectoryCommand(path),
            "powershell" => $"{(OperatingSystem.IsWindows() ? _clearWindowsInput : "\u0001\u000b")}Set-Location -LiteralPath ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(path))}')))\r",
            "sh" when !path.Contains('\r') && !path.Contains('\n') => $"\u0015cd '{path.Replace("'", "'\"'\"'")}'\r",
            _ => null,
        };
    }

    public void Dispose()
    {
        startupDirectory?.Delete(recursive: true);
    }

    private static string BashPath(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return path;
        }

        string result = path.Replace('\\', '/');
        return result.Length > 1 && result[1] == ':' ? "/" + result.Remove(1, 1) : result;
    }

    private static string GetCmdDirectoryCommand(string path)
    {
        if (!path.Contains('%'))
        {
            return $"{_clearWindowsInput}cd /d \"{path}\"\r";
        }

        // SET /P reads the path before cmd can expand any percent-delimited names in it.
        string variable = $"_GITEXTENSIONS_CWD_{Guid.NewGuid():N}";
        return $"{_clearWindowsInput}set /p \"{variable}=\" <CON\r{path}\rcd /d \"%{variable}%\" & set \"{variable}=\"\r";
    }

    private static (EmbeddedShell Shell, PtyOptions Options) CreateCmd(PtyOptions options)
    {
        options.App = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        options.CommandLine = ["/D", "/Q", "/V:OFF"];
        options.Environment["PROMPT"] = "$E]133;A$E\\$P$G $E]133;B$E\\";
        return (new EmbeddedShell(Cmd), options);
    }
}
