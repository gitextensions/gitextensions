using GitCommands;

namespace GitExtensions.Platform.Terminal;

/// <summary>
///  Resolve the script destination before choosing the console renderer.
/// </summary>
internal readonly record struct ScriptLaunch(string Command, string Arguments)
{
    internal static ScriptLaunch User(string command, string? arguments)
        => FlatpakShellSettings.HostEnabled
            ? new("/app/bin/gitextensions-host-tool", command.Quote() + " " + arguments)
            : new(command, arguments ?? string.Empty);

    internal static ScriptLaunch Generated(string interpreter, string arguments)
        => new(interpreter, arguments);
}
