using GitCommands;
using GitCommands.Settings;
using GitExtensions.Platform;

namespace GitUI.ConsoleEmulation.Embedded;

internal static class FlatpakShellSettings
{
    private static Func<bool> _isFlatpak = static () => AppPlatform.IsFlatpak;

    internal static BooleanSetting UseHostShell { get; } = new(new AppSettingsPath(nameof(FlatpakShellSettings)), nameof(UseHostShell), defaultValue: false);

    internal static bool IsFlatpak => _isFlatpak();

    // parity-scaffolding: substitutes sandbox presence while running the same settings and launch code headlessly.
    internal static class TestAccessor
    {
        internal static Func<bool> IsFlatpak
        {
            get => _isFlatpak;
            set => _isFlatpak = value;
        }
    }
}
