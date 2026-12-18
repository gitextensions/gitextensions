using Avalonia.Threading;
using GitUI.Compat;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace GitUI.Infrastructure.Telemetry;

internal sealed class MonitorsTelemetryInitializer : ITelemetryInitializer
{
    public void Initialize(ITelemetry telemetry)
    {
        IDictionary<string, string> properties = telemetry.Context.GlobalProperties;

        // Avalonia exposes screens through a top level, which may not exist at startup or exit.
        if (!Dispatcher.UIThread.CheckAccess() || ApplicationForms.FindShownWindow()?.Screens is not { } screens)
        {
            return;
        }

        properties["Monitor count"] = screens.All.Count.ToString();
        properties["Monitor primary DPI"] = Math.Round(96 * (screens.Primary?.Scaling ?? 1)).ToString();

        for (int i = 0; i < screens.All.Count; i++)
        {
            string key = screens.All[i].IsPrimary ? "primary" : $"secondary{i}";

            Avalonia.PixelRect bounds = screens.All[i].Bounds;
            properties[$"Monitor {key} resolution"] = $"{bounds.Width}x{bounds.Height}";
        }
    }
}
