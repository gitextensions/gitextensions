namespace GitExtensions.Platform.Distribution;

/// <summary>
///  What <see cref="DistributionDetector"/> reads from the running process and its machine.
/// </summary>
public interface IDistributionEnvironment
{
    OperatingSystemFamily Os { get; }

    /// <summary>
    ///  The directory holding the application, where a packager places <c>packaging.json</c>.
    /// </summary>
    string BaseDirectory { get; }

    /// <summary>
    ///  The application configuration file holding the <c>IsPortable</c> application setting, if any.
    /// </summary>
    string? ApplicationConfigurationFile { get; }

    /// <summary>
    ///  Whether the process runs with MSIX package identity.
    /// </summary>
    bool HasPackageIdentity { get; }

    string? GetEnvironmentVariable(string name);

    bool FileExists(string path);

    /// <summary>
    ///  Reads a whole text file.
    /// </summary>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    string ReadAllText(string path);
}
