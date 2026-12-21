using System.Reflection;
using GitCommands;

namespace GitExtensions.Platform.Host;

internal static class BuiltInEditor
{
    internal static string[] GetEditors(Func<string> notepadPlusPlus, Func<string> vsCode, Func<string> zed, Func<string> sublimeText)
    {
        if (!AppPlatform.IsWindows)
        {
            return
            [
                GetBuiltInEditorCommand(),
                "vi",
                "vim",
                "nano",
                vsCode(),
                zed(),
                sublimeText(),
            ];
        }

        return
        [
            GetBuiltInEditorCommand(),
            "vi",
            "notepad",
            notepadPlusPlus(),
            sublimeText(),
            vsCode(),
            zed(),
        ];
    }

    internal static bool Owns(string? command)
        => command is not null && (string.Equals(command, GetBuiltInEditorCommand(), FileSystemPath.Comparison)
            || (!AppPlatform.IsFlatpak && string.Equals(command, FormatBuiltInEditorCommand(null, null), FileSystemPath.Comparison)));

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
            return ApplicationLaunch.Describe(processPath, entryAssembly).EntryAssembly is { } entry
                ? $"{host} {QuoteEditorPath(entry)} fileeditor"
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
