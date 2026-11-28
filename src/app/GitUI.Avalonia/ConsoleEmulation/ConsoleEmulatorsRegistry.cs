using GitCommands.Settings;
using GitUI.ConsoleEmulation.Embedded;
using GitUI.ConsoleEmulation.PlainText;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.ConsoleEmulation;

internal sealed class ConsoleEmulatorsRegistry(
    IConsoleEmulator[] consoleEmulators,
    ISetting<string> consoleEmulatorName,
    ISetting<string> consoleEmulatorTheme,
    Func<WinFormsShims.Font?> consoleFont)
    : IConsoleEmulatorsRegistry
{
    public IReadOnlyCollection<IConsoleEmulator> AvailableConsoleEmulators { get; } =
        consoleEmulators.Where(x => x.IsSupportedInCurrentEnvironment).ToArray();

    /// <summary>
    ///  Creates a console process controller for the plain-text fallback.
    /// </summary>
    public IConsoleCommandRunner CreateCommandController()
    {
        // Fallback to no console emulation
        return PlainTextConsoleEmulatorsRegistry.Instance.CreateCommandController();
    }

    /// <summary>
    ///  Creates a console shell controller for the configured emulator, if available.
    /// </summary>
    public IConsoleShellRunner? CreateShellRunner()
    {
        if (TryGetConfiguredConsoleEmulator() is { } configuredEmulator)
        {
            return configuredEmulator.CreateShellRunner(ResolveSettings(configuredEmulator));
        }

        if (TryGetFallbackConsoleEmulator() is { } fallbackConsoleEmulator)
        {
            return fallbackConsoleEmulator.CreateShellRunner(ResolveSettings(fallbackConsoleEmulator));
        }

        return null;
    }

    private ConsoleEmulatorSettings ResolveSettings(IConsoleEmulator emulator)
    {
        return new ConsoleEmulatorSettings(ResolveTheme(emulator), consoleFont());
    }

    private string? ResolveTheme(IConsoleEmulator emulator)
    {
        string? configured = consoleEmulatorTheme.Value;
        if (!string.IsNullOrEmpty(configured)
            && emulator.AvailableThemes.Contains(configured, StringComparer.OrdinalIgnoreCase))
        {
            return configured;
        }

        return emulator.DefaultTheme;
    }

    private IConsoleEmulator? TryGetConfiguredConsoleEmulator()
    {
        return AvailableConsoleEmulators
            .FirstOrDefault(p => string.Equals(p.Name, consoleEmulatorName.Value, StringComparison.OrdinalIgnoreCase));
    }

    private IConsoleEmulator? TryGetFallbackConsoleEmulator()
    {
        // The portable PTY replaces ConEmu. The redirected shell remains usable without a PTY.
        return AvailableConsoleEmulators.OfType<EmbeddedConsoleEmulator>().FirstOrDefault()
            ?? AvailableConsoleEmulators.FirstOrDefault();
    }
}
