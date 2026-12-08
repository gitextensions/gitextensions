using System.Reflection;
using GitExtensions.Platform.Native.Windows;

namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Reads the detection inputs from the running process.
/// </summary>
internal sealed class SystemDistributionEnvironment : IDistributionEnvironment
{
    internal static readonly SystemDistributionEnvironment Instance = new();

    private SystemDistributionEnvironment()
    {
    }

    public OperatingSystemFamily Os => Platform.CurrentOperatingSystem;

    public string BaseDirectory => AppContext.BaseDirectory;

    // The configuration system reads application settings from the entry assembly's ".config" file.
    public string? ApplicationConfigurationFile
        => Assembly.GetEntryAssembly()?.Location is { Length: > 0 } location ? location + ".config" : null;

    public bool HasPackageIdentity => OperatingSystem.IsWindows() && Kernel32.HasPackageIdentity();

    public string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public bool FileExists(string path) => File.Exists(path);

    public string ReadAllText(string path) => File.ReadAllText(path);
}
