using GitExtensions.Platform.Distribution;

namespace GitExtensionsTests;

/// <summary>
///  Detection inputs held in memory: files by path, and environment variables by name.
/// </summary>
internal sealed class FakeDistributionEnvironment(OperatingSystemFamily os) : IDistributionEnvironment
{
    internal const string ApplicationDirectory = "/opt/gitextensions";

    /// <summary>
    ///  File contents by path. A <see langword="null"/> content exists but cannot be read.
    /// </summary>
    public Dictionary<string, string?> Files { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Variables { get; } = new(StringComparer.Ordinal);

    public OperatingSystemFamily Os { get; } = os;

    public string BaseDirectory => ApplicationDirectory;

    public string? ApplicationConfigurationFile { get; set; } = ApplicationDirectory + "/GitExtensions.Avalonia.dll.config";

    public bool HasPackageIdentity { get; set; }

    public string PackagingFile => Path.Join(ApplicationDirectory, DistributionDetector.PackagingFileName);

    public string? GetEnvironmentVariable(string name) => Variables.GetValueOrDefault(name);

    public bool FileExists(string path) => Files.ContainsKey(path);

    public string ReadAllText(string path)
        => Files.TryGetValue(path, out string? text)
            ? text ?? throw new UnauthorizedAccessException($"Access to {path} is denied.")
            : throw new FileNotFoundException($"{path} does not exist.", path);
}
