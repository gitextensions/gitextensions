using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Terminal;

namespace GitUI.ScriptsEngine;

public static class PowerShellHelper
{
    internal static void RunPowerShell(string command, string? argument, string workingDir, bool runInBackground)
    {
        string executableName = GetExecutableName();
        string arguments = (runInBackground ? string.Empty : "-NoExit")
            + " -ExecutionPolicy Unrestricted -Command \"" + command + " " + argument + "\"";
        EnvironmentConfiguration.SetEnvironmentVariables();

        ScriptLaunch launch = ScriptLaunch.User(executableName, arguments);
        IExecutable executable = new Executable(launch.Command, workingDir);
        _ = executable.Start(launch.Arguments, createWindow: !runInBackground);
    }

    internal static string GetExecutableName()
        => ShellCatalog.GetDefaultPowerShellExecutable();
}
