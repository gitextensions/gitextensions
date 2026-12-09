using GitExtensions.Platform;
using GitExtensions.Platform.Terminal;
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

    public bool IsSupportedInCurrentEnvironment => AppPlatform.IsLinux
        || AppPlatform.IsMacOS
        || AppPlatform.IsWindowsVersionAtLeast(10, 0, 17763);

    public IReadOnlyCollection<string> AvailableThemes => EmbeddedConsoleTheme.Names;

    public string? DefaultTheme => null;

    public IConsoleCommandRunner CreateCommandRunner(ConsoleEmulatorSettings settings)
        => new EmbeddedConsoleCommandRunner(settings, PtyProvider.SpawnAsync);

    public IConsoleShellRunner CreateShellRunner(ConsoleEmulatorSettings settings)
        => new EmbeddedConsoleShellRunner(settings, PtyProvider.SpawnAsync, FlatpakHostShell.Default);
}
