using System.Diagnostics;
using GitCommands;
using GitExtensions.Platform.Git;

namespace GitExtensions.Platform.Host;

internal static class ApplicationProcess
{
    internal static string? ScriptExecutable
        => OperatingSystem.IsWindows() ? AppSettings.GetGitExtensionsFullPath() : Environment.ProcessPath;

    internal static ProcessStartInfo CreateStartInfo(params string[] arguments)
        => CreateStartInfo(GetExecutable(), Environment.GetCommandLineArgs(), arguments);

    internal static ProcessStartInfo CreateStartInfo(string executable, string[] commandLine, IEnumerable<string> arguments)
    {
        ProcessStartInfo start = new(executable) { UseShellExecute = false };
        GitAskPass.RestoreInheritedEnvironment(start.Environment);
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            // The managed assembly is the first argument consumed by the .NET host.
            start.ArgumentList.Add(commandLine[0]);
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    internal static ProcessStartInfo CreateRestartStartInfo(string executable, string[] commandLine)
    {
        ProcessStartInfo start = CreateStartInfo(executable, commandLine, commandLine.Skip(1));
        start.WorkingDirectory = Environment.CurrentDirectory;
        return start;
    }

    internal static void Restart()
        => Start(CreateRestartStartInfo(GetExecutable(), Environment.GetCommandLineArgs()));

    internal static void Start(params string[] arguments)
        => Start(CreateStartInfo(arguments));

    internal static void Start(ProcessStartInfo start)
    {
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Git Extensions.");
    }

    private static string GetExecutable()
        => Environment.ProcessPath ?? throw new InvalidOperationException("Could not find the Git Extensions executable.");
}
