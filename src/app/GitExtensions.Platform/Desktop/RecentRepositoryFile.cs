using GitExtensions.Extensibility;

namespace GitExtensions.Platform.Desktop;

internal static class RecentRepositoryFile
{
    internal static string? ReadWorkingDirectory(string path)
    {
        string contents = File.ReadAllText(path);
        if (Directory.Exists(contents))
        {
            return contents;
        }

        // Older files may have surrounding whitespace or metadata after the first line.
        string trimmed = contents.Trim();
        if (Directory.Exists(trimmed))
        {
            return trimmed;
        }

        string? firstLine = trimmed.LazySplit('\n').FirstOrDefault();
        return Directory.Exists(firstLine) ? firstLine : null;
    }
}
