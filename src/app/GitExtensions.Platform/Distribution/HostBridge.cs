namespace GitExtensions.Platform.Distribution;

/// <summary>
///  How the application starts programs installed on the host.
/// </summary>
public enum HostBridge
{
    /// <summary>Host programs are started directly.</summary>
    Direct,

    /// <summary>Host programs are started through <c>flatpak-spawn --host</c>.</summary>
    FlatpakSpawn,
}
