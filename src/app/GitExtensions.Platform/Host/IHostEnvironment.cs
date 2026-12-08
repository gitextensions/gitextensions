using System.Diagnostics;
using GitExtensions.Platform.Distribution;

namespace GitExtensions.Platform.Host;

/// <summary>
///  Finds, starts and shares files with the programs installed where the user's programs live, across any sandbox
///  boundary. This is the only place that knows how a sandbox reaches the host.
/// </summary>
public interface IHostEnvironment
{
    HostBridge Bridge { get; }

    /// <summary>
    ///  Finds a program on the host: an absolute path, or a name on the host <c>PATH</c> (plus Homebrew on macOS).
    ///  On Linux, when the name is not on the <c>PATH</c>, the first installed Flatpak application among
    ///  <paramref name="flatpakAppIds"/> is returned as <c>flatpak run &lt;id&gt;</c>.
    /// </summary>
    /// <returns>The program, or <see langword="null"/> when the host does not have it.</returns>
    /// <exception cref="HostUnavailableException">The host cannot be asked.</exception>
    Task<HostProgram?> LocateAsync(string name, IReadOnlyCollection<string>? flatpakAppIds = null, CancellationToken cancellationToken = default);

    /// <summary>
    ///  Describes how to start <paramref name="program"/> on the host, for callers that redirect its streams.
    /// </summary>
    /// <param name="workingDirectory">The working directory as this process sees it.</param>
    /// <param name="environment">Variables the host program receives in addition to the inherited ones.</param>
    /// <exception cref="ArgumentException">The host cannot see <paramref name="workingDirectory"/>.</exception>
    ProcessStartInfo CreateStartInfo(
        HostProgram program,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null);

    /// <summary>
    ///  Starts <paramref name="program"/> on the host.
    /// </summary>
    /// <exception cref="HostUnavailableException">The sandbox may not start host programs.</exception>
    Process Launch(HostProgram program, IEnumerable<string> arguments, string? workingDirectory = null);

    /// <summary>
    ///  Translates an absolute path as this process sees it into the path a host program sees.
    /// </summary>
    /// <returns>The host path, or <see langword="null"/> when the file exists only inside the sandbox.</returns>
    string? HostPath(string path);

    /// <summary>
    ///  Returns a host path at which a host program can read the file, copying it to shared storage when the host
    ///  cannot see it where it is.
    /// </summary>
    /// <exception cref="HostUnavailableException">No shared storage is available.</exception>
    string ShareFile(string path);
}
