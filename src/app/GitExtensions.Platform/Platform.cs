using GitExtensions.Platform.Distribution;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform;

/// <summary>
///  The single entry point to the platform layer. It looks at the operating system and the distribution profile and
///  picks the implementations; code outside this project asks it what to do instead of checking either itself.
/// </summary>
/// <remarks>
///  The profile is detected on first use. Code in a <c>GitExtensions</c> namespace sees the
///  <c>GitExtensions.Platform</c> namespace before this type, so it names the type with an alias or in full.
/// </remarks>
public static class Platform
{
    private static readonly Lock _sync = new();
    private static Services? _services;

    /// <summary>
    ///  How the application was installed.
    /// </summary>
    public static DistributionProfile Profile => GetServices().Profile;

    /// <summary>
    ///  Finds, starts and shares files with host programs, across the sandbox boundary when there is one.
    /// </summary>
    public static IHostEnvironment Host => GetServices().Host;

    internal static OperatingSystemFamily CurrentOperatingSystem
        => OperatingSystem.IsWindows() ? OperatingSystemFamily.Windows
            : OperatingSystem.IsMacOS() ? OperatingSystemFamily.MacOS
            : OperatingSystemFamily.Linux;

    internal static IHostEnvironment CreateHost(DistributionProfile profile)
        => profile.HostBridge switch
        {
            HostBridge.FlatpakSpawn => new FlatpakHostEnvironment(),
            _ => new DirectHostEnvironment(profile.Os),
        };

    private static Services GetServices()
    {
        Services? services = Volatile.Read(ref _services);
        if (services is not null)
        {
            return services;
        }

        lock (_sync)
        {
            _services ??= Create(DistributionDetector.Detect(SystemDistributionEnvironment.Instance));
            return _services;
        }
    }

    private static Services Create(DistributionProfile profile)
        => new(profile, CreateHost(profile));

    internal static TestAccessor GetTestAccessor() => default;

    private sealed record Services(DistributionProfile Profile, IHostEnvironment Host);

    internal readonly struct TestAccessor
    {
        /// <summary>
        ///  Replaces the platform with <paramref name="profile"/> and its implementations, or with
        ///  <paramref name="host"/> when given, until the returned scope is disposed.
        /// </summary>
        public IDisposable Replace(DistributionProfile profile, IHostEnvironment? host = null)
        {
            ArgumentNullException.ThrowIfNull(profile);
            lock (_sync)
            {
                Services? previous = _services;
                _services = new Services(profile, host ?? CreateHost(profile));
                return new Restore(previous);
            }
        }
    }

    private sealed class Restore(Services? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (_sync)
            {
                _services = previous;
            }
        }
    }
}
