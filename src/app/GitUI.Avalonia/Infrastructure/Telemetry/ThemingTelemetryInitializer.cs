using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

// The shared theme uses the portable WinForms enum.
using SystemColorMode = GitExtensions.Shims.WinForms.SystemColorMode;

namespace GitUI.Infrastructure.Telemetry;

internal sealed class ThemingTelemetryInitializer : ITelemetryInitializer
{
    public void Initialize(ITelemetry telemetry)
    {
        IDictionary<string, string> properties = telemetry.Context.GlobalProperties;
        GitExtUtils.GitUI.Theming.ThemeSettings themeSettings = Theming.ThemeModule.Settings;
        properties["Theme dark"] = FlagString(themeSettings.Theme.SystemColorMode == SystemColorMode.Dark);
        properties["Theme builtin"] = FlagString(themeSettings.Theme.Id.IsBuiltin);
        properties["Theme systemstyles"] = FlagString(themeSettings.UseSystemVisualStyle);
    }

    private static string FlagString(bool value) =>
        value ? "1" : "0";
}
