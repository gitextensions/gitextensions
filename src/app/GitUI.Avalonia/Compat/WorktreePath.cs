using GitCommands.Git;
using GitExtensions.Extensibility.Git;

namespace GitUI.Compat;

internal static class WorktreePath
{
    private static readonly GitDirectoryResolver _gitDirectoryResolver = new();

    public static bool AreEqual(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return false;
        }

        string firstPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        string secondPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(firstPath, secondPath, comparison);
    }

    public static bool IsCurrent(IGitModule module, string path)
        => AreEqual(module.WorkingDir, path)
            || (!string.IsNullOrEmpty(module.WorkingDirGitDir) && AreEqual(module.WorkingDirGitDir, GetLinkedGitDirectory(path)));

    public static string? GetLinkedGitDirectory(string path)
    {
        try
        {
            if (File.Exists(Path.Combine(path, ".git")))
            {
                string directory = _gitDirectoryResolver.Resolve(path);
                if (!AreEqual(directory, path) && Directory.Exists(directory))
                {
                    return directory;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }
}
