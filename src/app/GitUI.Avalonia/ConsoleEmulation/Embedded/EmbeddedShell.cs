using System.Text;
using GitExtensions.Platform;
using GitExtensions.Platform.Terminal;
using GitUI.Shells;
using Porta.Pty;
using XTerm.Input;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedShell(string shell, DirectoryInfo? startupDirectory = null) : IDisposable
{
    private const string Cmd = "cmd";

    private static readonly string _clearWindowsInput = Win32InputGenerator.GenerateKeyPress(
        virtualKeyCode: 0x1b, scanCode: 1, unicodeChar: '\u001b', Win32InputGenerator.ControlKeyState.None);

    internal bool IsBash => shell == BashShell.ShellName;

    internal const string BashStartup = ShellStartup.BashStartup;

    internal static async Task<(EmbeddedShell Shell, PtyOptions Options)> CreateAsync(string workDir, int cols, int rows, CancellationToken cancellationToken)
    {
        (string shell, DirectoryInfo? startupDirectory, PtyOptions options) = await EmbeddedShellProcess.CreateAsync(workDir, cols, rows, cancellationToken);
        return (new EmbeddedShell(shell, startupDirectory), options);
    }

    internal string? GetChangeDirCommand(string path)
    {
        // Clear the interactive input line at the prompt before submitting the repository path.
        return shell switch
        {
            BashShell.ShellName => $"\u0001\u000bcd -- $'{EmbeddedShellProcess.BashPath(path).Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "\\r").Replace("\n", "\\n")}'\r",
            Cmd => GetCmdDirectoryCommand(path),
            "powershell" => $"{(AppPlatform.IsWindows ? _clearWindowsInput : "\u0001\u000b")}Set-Location -LiteralPath ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(path))}')))\r",
            "sh" when !path.Contains('\r') && !path.Contains('\n') => $"\u0015cd '{path.Replace("'", "'\"'\"'")}'\r",
            _ => null,
        };
    }

    public void Dispose()
    {
        startupDirectory?.Delete(recursive: true);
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
}
