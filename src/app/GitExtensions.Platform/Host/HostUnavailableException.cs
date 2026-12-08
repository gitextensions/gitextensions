namespace GitExtensions.Platform.Host;

/// <summary>
///  The host cannot be reached from this installation, for example because the user revoked a Flatpak's
///  host-command permission.
/// </summary>
/// <remarks>
///  Derives from <see cref="PlatformNotSupportedException"/>, which the existing launch failure boundaries report.
/// </remarks>
public sealed class HostUnavailableException : PlatformNotSupportedException
{
    public HostUnavailableException(string message)
        : base(message)
    {
    }

    public HostUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
