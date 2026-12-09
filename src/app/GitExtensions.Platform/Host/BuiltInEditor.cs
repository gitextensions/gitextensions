using System.Reflection;
using GitCommands;
using GitExtensions.Platform;

namespace GitUI.Compat;

internal static class BuiltInEditor
{
    internal static string GetBuiltInEditorCommand()
    {
        if (AppPlatform.IsFlatpak)
        {
            // Cross-platform constraint: the saved editor must also run from the host's Git, including host-private temporary files.
            return FlatpakToolEnvironment.GetBuiltInEditorCommand();
        }

        return FormatBuiltInEditorCommand(Environment.ProcessPath, Assembly.GetEntryAssembly()?.Location);
    }

    // A framework-dependent launch needs the managed application argument before the fileeditor verb.
    internal static string FormatBuiltInEditorCommand(string? processPath, string? entryAssembly)
    {
        const string application = "GitExtensions.Avalonia";
        if (processPath is not null && Path.GetFileName(entryAssembly) == application + ".dll")
        {
            string host = QuoteEditorPath(processPath);
            return string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase)
                ? $"{host} {QuoteEditorPath(entryAssembly!)} fileeditor"
                : $"{host} fileeditor";
        }

        string executableName = OperatingSystem.IsWindows() ? application + ".exe" : application;
        return $"{QuoteEditorPath(Path.Combine(AppContext.BaseDirectory, executableName))} fileeditor";

        static string QuoteEditorPath(string path)
        {
            string shellPath = path.ToPosixPath();
            if (shellPath.IndexOfAny(['$', '`', '"', '\\']) < 0)
            {
                return $"\"{shellPath}\"";
            }

            // Git reads this through sh. Adjacent quotes preserve apostrophes through Windows settings normalization.
            return "'" + shellPath.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
        }
    }
}
