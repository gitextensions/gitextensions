using GitCommands;
using GitCommands.Settings;

namespace GitExtensions.Platform.Terminal;

internal static class FlatpakShellSettings
{
    // parity-scaffolding: keep simulated availability local to the shell, away from cached tool discovery.
    private static bool? _available;

    internal static BooleanSetting UseHostShell { get; } = new(new AppSettingsPath(nameof(FlatpakShellSettings)), nameof(UseHostShell), defaultValue: false);

    internal static bool Available => _available ?? AppPlatform.IsFlatpak;

    internal static bool HostEnabled => Available && UseHostShell.Value;

    internal static bool ForwardConsoleCommand(string command)
        => HostEnabled && !command.StartsWith("/app/", StringComparison.Ordinal)
            && command != AppSettings.GitCommand && command != "git";

    internal static class TestAccessor
    {
        internal static bool? Available
        {
            get => _available;
            set => _available = value;
        }
    }
}
