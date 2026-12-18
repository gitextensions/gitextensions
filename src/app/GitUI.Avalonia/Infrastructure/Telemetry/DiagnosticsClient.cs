// The original idea and the implementation are borrowed from  https://github.com/NuGetPackageExplorer/NuGetPackageExplorer
// Credits to https://github.com/clairernovotny

using Avalonia.Controls.ApplicationLifetimes;
using GitCommands;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.Extensibility;

namespace GitUI.Infrastructure.Telemetry;

public static class DiagnosticsClient
{
    private static Lazy<TelemetryClient>? _client;

    private static bool Enabled => _client is not null && AppSettings.TelemetryEnabled.Value == true;

    public static void Initialize(bool isDirty, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // The desktop SDK also installs exception handlers. Do not initialize it before consent.
        _client = new(() => CreateClient(isDirty, TelemetryConfiguration.CreateDefault()));

        // Avalonia reports exit on its desktop lifetime.
        desktop.Exit += (s, e) =>
        {
            TrackEvent("AppExit");
            OnExit();
        };
    }

    private static TelemetryClient CreateClient(bool isDirty, TelemetryConfiguration configuration)
    {
        configuration.TelemetryInitializers.Add(new AppEnvironmentTelemetryInitializer());
        configuration.TelemetryInitializers.Add(new AppInfoTelemetryInitializer(isDirty));
        configuration.TelemetryInitializers.Add(new MonitorsTelemetryInitializer());
        configuration.TelemetryInitializers.Add(new ThemingTelemetryInitializer());

        // Honor a later opt-out for events raised directly by the configured SDK modules too.
        configuration.DefaultTelemetrySink.TelemetryProcessorChainBuilder.Use(next => new ConsentProcessor(next)).Build();
        TelemetryClient client = new(configuration);

        // override capture of the hostname
        // https://github.com/Microsoft/ApplicationInsights-dotnet/blob/80025b5d79cc52485510d422cfa5a0a8159dac83/src/Microsoft.ApplicationInsights/TelemetryClient.cs#L544
        client.Context.Cloud.RoleInstance = AppSettings.ApplicationName;
        client.Context.Cloud.RoleName = AppSettings.ApplicationName;

        return client;
    }

    public static void TrackEvent(string eventName, IDictionary<string, string>? properties = null, IDictionary<string, double>? metrics = null)
    {
        if (!Enabled)
        {
            return;
        }

        _client!.Value.TrackEvent(eventName, properties, metrics);
    }

    public static void TrackTrace(string evt)
    {
        if (!Enabled)
        {
            return;
        }

        _client!.Value.TrackTrace(evt);
    }

    public static void Notify(Exception exception)
    {
        if (!Enabled)
        {
            return;
        }

        _client!.Value.TrackException(exception);
    }

    public static void TrackPageView(string pageName)
    {
        if (!Enabled)
        {
            return;
        }

        _client!.Value.TrackPageView(pageName);
    }

    private static void OnExit()
    {
        if (!Enabled)
        {
            return;
        }

        _client!.Value.Flush();

        // Allow time for flushing:
        System.Threading.Thread.Sleep(1000);
    }

    private sealed class ConsentProcessor(ITelemetryProcessor next) : ITelemetryProcessor
    {
        public void Process(ITelemetry item)
        {
            if (Enabled)
            {
                next.Process(item);
            }
        }
    }

    // parity-scaffolding: exercise the same client with a recording channel only.
    internal readonly struct TestAccessor
    {
        internal static void SetConfiguration(TelemetryConfiguration? configuration)
            => _client = configuration is null ? null : new(() => CreateClient(false, configuration));
    }
}
