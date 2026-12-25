using GitCommands;

namespace GitExtensions.Platform.Terminal;

/// <summary>
///  Resolve the script destination before choosing the console renderer.
/// </summary>
internal readonly record struct ScriptLaunch(string Command, string Arguments)
{
    internal bool KeepOpen { get; private init; }

    internal static ScriptLaunch PowerShell(string executable, string command, string? argument, bool runInBackground)
    {
        // Only Windows can allocate a console with CreateProcess. Elsewhere the process
        // dialog keeps the output visible after pwsh exits, including with auto-close on.
        bool createWindow = !runInBackground && AppPlatform.IsWindows;
        string arguments = (createWindow ? "-NoExit " : string.Empty)
            + "-ExecutionPolicy Unrestricted -Command \"" + command + " " + argument + "\"";
        return User(executable, arguments) with { KeepOpen = !runInBackground && !createWindow };
    }

    internal static ScriptLaunch User(string command, string? arguments)
        => FlatpakShellSettings.HostEnabled
            ? new("/app/bin/gitextensions-host-tool", command.Quote() + " " + arguments)
            : new(command, arguments ?? string.Empty);

    internal static ScriptLaunch Generated(string interpreter, string arguments)
        => new(interpreter, arguments);
}
