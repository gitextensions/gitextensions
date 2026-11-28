using GitUI.ConsoleEmulation.PlainText;
using Porta.Pty;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class EmbeddedConsoleEmulator : IConsoleEmulator
{
    public string Name => "EmbeddedTerminal";

    public string DisplayName
    {
        get
        {
            using EmbeddedConsoleMessages messages = EmbeddedConsoleMessages.GetTranslated();
            return messages.Name;
        }
    }

    public bool IsSupportedInCurrentEnvironment => OperatingSystem.IsLinux()
        || OperatingSystem.IsMacOS()
        || OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

    public IReadOnlyCollection<string> AvailableThemes => EmbeddedConsoleTheme.Names;

    public string? DefaultTheme => null;

    public IConsoleCommandRunner CreateCommandRunner(ConsoleEmulatorSettings settings)
        => new PlainTextConsoleCommandRunner(settings);

    public IConsoleShellRunner CreateShellRunner(ConsoleEmulatorSettings settings)
        => new EmbeddedConsoleShellRunner(settings, PtyProvider.SpawnAsync, FlatpakHostShell.Default);
}
