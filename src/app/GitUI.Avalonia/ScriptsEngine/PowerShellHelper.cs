using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Terminal;

namespace GitUI.ScriptsEngine;

public static class PowerShellHelper
{
    internal static bool RunPowerShell(string command, string? argument, string workingDir, bool runInBackground, Func<ScriptLaunch, bool> showScript)
    {
        string executableName = GetExecutableName();
        EnvironmentConfiguration.SetEnvironmentVariables();

        ScriptLaunch launch = ScriptLaunch.PowerShell(executableName, command, argument, runInBackground);
        if (launch.KeepOpen)
        {
            return showScript(launch);
        }

        IExecutable executable = new Executable(launch.Command, workingDir);
        _ = executable.Start(launch.Arguments, createWindow: !runInBackground);
        return true;
    }

    internal static string GetExecutableName()
        => ShellCatalog.GetDefaultPowerShellExecutable();
}
