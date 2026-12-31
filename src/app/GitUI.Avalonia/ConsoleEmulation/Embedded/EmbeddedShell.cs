using GitExtensions.Platform.Terminal;
using GitUI.Shells;
using Porta.Pty;
using XTerm.Input;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedShell(string shell, DirectoryInfo? startupDirectory = null) : IDisposable
{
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
        => EmbeddedShellProcess.GetChangeDirCommand(shell, path, _clearWindowsInput);

    public void Dispose()
    {
        startupDirectory?.Delete(recursive: true);
    }
}
