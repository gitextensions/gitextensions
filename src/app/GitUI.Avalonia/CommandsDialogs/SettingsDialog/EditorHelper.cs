using System.Reflection;
using GitCommands;
using GitExtensions.Platform;
using GitUI.Compat;

namespace GitUI.CommandsDialogs.SettingsDialog;

public static class EditorHelper
{
    public static string[] GetEditors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return
            [
                GetBuiltInEditorCommand(),
                "vi",
                "vim",
                "nano",
                GetVsCode(),
                GetZed(),
                GetSublimeText(),
            ];
        }

        return
        [
            GetBuiltInEditorCommand(),
            "vi",
            "notepad",
            GetNotepadPlusPlus(),
            GetSublimeText(),
            GetVsCode(),
            GetZed(),
        ];
    }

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

    private static string GetNotepadPlusPlus()
        => GetEditorCommandLine("notepad++.exe", "-multiInst -nosession", "notepad++");

    private static string GetVsCode()
        => GetEditorCommandLine("code.exe", "--new-window --wait", "Microsoft VS Code");

    private static string GetZed()
        => GetEditorCommandLine("zed.exe", "--wait", "Zed.dev");

    // http://stackoverflow.com/questions/8951275/git-config-core-editor-how-to-make-sublime-text-the-default-editor-for-git-on
    private static string GetSublimeText()
        => GetEditorCommandLine("sublime_text.exe", "--new-window --wait", "Sublime Text");

    private static string GetEditorCommandLine(string executableName, string commandLineParameter, params string[] installFolders)
    {
        string exec = executableName.FindInFolders(installFolders);

        // Cross-platform constraint: supplement the shared search with native installation locations.
        if (string.IsNullOrEmpty(exec) && PlatformToolLocator.Current.FindForConfiguration(executableName) is LocatedTool tool)
        {
            return PlatformToolLocator.GetEditorCommand(tool, commandLineParameter);
        }

        if (string.IsNullOrEmpty(exec))
        {
            // hoping the tool is available in the PATH
            exec = PlatformToolLocator.Current.GetFallbackExecutableName(executableName);
        }
        else
        {
            exec = $"\"{exec}\"";
        }

        return $"{exec} {commandLineParameter}";
    }
}
