namespace GitExtensions.Platform.Host;

/// <summary>
///  Supplies the file names accepted by an executable picker on the current platform.
/// </summary>
public static class ExecutableFilePatterns
{
    /// <summary>
    ///  Returns the executable file name, with an optional command script name on Windows.
    /// </summary>
    public static IReadOnlyList<string> For(string executableName, bool includeWindowsCommandScript = false)
    {
        if (!AppPlatform.IsWindows)
        {
            return [executableName];
        }

        return includeWindowsCommandScript
            ? [executableName + ".exe", executableName + ".cmd"]
            : [executableName + ".exe"];
    }
}
