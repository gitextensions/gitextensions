using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Host;
using GitExtensions.Platform.Terminal;

namespace GitUI.Compat;

/// <summary>
///  Launches another instance through the existing executable boundary.
/// </summary>
internal static class GitExtensionsProcess
{
    // parity-scaffolding: intercept the external process without replacing command routing.
    internal static Func<string, string, IProcess>? StartForTesting { get; set; }

    internal static IProcess Start(string arguments, string workingDirectory)
    {
        // The child recovers the original SSH_ASKPASS from the inherited application marker.
        ScriptLaunch launch = ApplicationProcess.Current.WithArguments(arguments);
        return StartForTesting is { } start ? start(launch.Arguments, workingDirectory)
            : new Executable(launch.Command, workingDirectory).Start(launch.Arguments);
    }
}
