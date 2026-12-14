using GitCommands;
using GitCommands.Utils;

namespace GitUI.CommandsDialogs.SettingsDialog;

public static class EditorHelper
{
    public static string[] GetEditors()
    {
        return
        [
            AppSettings.FileEditorCommand,
            "vi",
            "notepad",
            GetNotepadPlusPlus(),
            GetSublimeText(),
            GetVsCode(),
            GetZed(),
        ];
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

        if (string.IsNullOrEmpty(exec))
        {
            // hoping the tool is available in the PATH
            exec = Path.GetExtension(executableName) == ".exe" ? Path.GetFileNameWithoutExtension(executableName) : executableName;
        }
        else
        {
            exec = $"\"{exec}\"";
        }

        return $"{exec} {commandLineParameter}";
    }
}
