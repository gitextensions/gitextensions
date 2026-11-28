using GitCommands;

namespace GitUI.ConsoleEmulation.PlainText;

// Unlike the WinForms fallback, Avalonia also provides the portable embedded plain-text shell.
internal sealed class PlainTextConsoleEmulatorsRegistry : IConsoleEmulatorsRegistry
{
    private static readonly PlainTextConsoleEmulator _emulator = new();
    public static PlainTextConsoleEmulatorsRegistry Instance { get; } = new();

    private PlainTextConsoleEmulatorsRegistry()
    {
    }

    public IReadOnlyCollection<IConsoleEmulator> AvailableConsoleEmulators
        => _emulator.IsSupportedInCurrentEnvironment ? [_emulator] : [];

    public IConsoleCommandRunner CreateCommandController()
    {
        return _emulator.CreateCommandRunner(GetSettings());
    }

    public IConsoleShellRunner? CreateShellRunner()
        => _emulator.IsSupportedInCurrentEnvironment
            ? _emulator.CreateShellRunner(GetSettings())
            : null;

    private ConsoleEmulatorSettings GetSettings()
        => new(Theme: null, Font: AppSettings.ConEmuConsoleFont);
}
