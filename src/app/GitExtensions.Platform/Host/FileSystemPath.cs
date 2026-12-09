using GitCommands;

namespace GitExtensions.Platform.Host;

internal static class FileSystemPath
{
    internal static StringComparison Comparison { get; } = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    internal static StringComparer Comparer { get; } = StringComparer.FromComparison(Comparison);

    internal static bool AreSameThemeDirectory(string? first, string? second)
        => string.Equals(first, second, OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : Comparison);

    // The shared Uri normalization trims whitespace that is part of a Unix file name.
    internal static bool HasSignificantTrailingWhitespace(string? path)
        => !OperatingSystem.IsWindows() && path is { Length: > 0 } && char.IsWhiteSpace(path[^1]);

    internal static string? ProtectWorkingDirectory(string? path, bool normalizeExistingUnixPath = false)
        => (normalizeExistingUnixPath ? !OperatingSystem.IsWindows() : HasSignificantTrailingWhitespace(path)) && Directory.Exists(path)
            ? Path.GetFullPath(path).EnsureTrailingPathSeparator()
            : path;

    internal static string? EnsureWorkingDirectorySeparator(string? path)
        => OperatingSystem.IsWindows() ? path : path.EnsureTrailingPathSeparator();

    internal static string FromCommandLineArgument(string path)
        => OperatingSystem.IsWindows() ? path.TrimEnd('"') : path;

    internal static ReadOnlySpan<char> WithPosixSeparators(ReadOnlySpan<char> path)
        => Path.DirectorySeparatorChar == '/' ? path : path.ToString().Replace(Path.DirectorySeparatorChar, '/');
}
