using System.Diagnostics;
using System.Reflection;
using GitCommands;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Terminal;

namespace GitExtensions.Platform.Host;

internal readonly record struct ApplicationLaunch(string Executable, string? EntryAssembly)
{
    internal static ApplicationLaunch Describe(string executable, string? entry)
        => new(executable, string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? !string.IsNullOrEmpty(entry) ? entry : throw new InvalidOperationException("Missing managed entry point.")
            : null);

    internal ScriptLaunch WithArguments(string? arguments)
    {
        string raw = arguments ?? string.Empty;
        if (EntryAssembly is not null)
        {
            raw = raw.Length == 0 ? EntryAssembly.Quote() : $"{EntryAssembly.Quote()} {raw}";
        }

        return new(Executable, raw);
    }

    internal ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments)
    {
        ProcessStartInfo start = new(Executable) { UseShellExecute = false };
        GitAskPass.RestoreInheritedEnvironment(start.Environment);
        if (EntryAssembly is not null)
        {
            start.ArgumentList.Add(EntryAssembly);
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }
}

internal static class ApplicationProcess
{
    internal static ApplicationLaunch Current
        => ApplicationLaunch.Describe(GetExecutable(), Assembly.GetEntryAssembly()?.Location);

    // Only Windows script aliases use the configured application path.
    internal static ApplicationLaunch ForScript
        => OperatingSystem.IsWindows()
            ? ApplicationLaunch.Describe(AppSettings.GetGitExtensionsFullPath(), Assembly.GetEntryAssembly()?.Location)
            : Current;

    internal static ProcessStartInfo CreateStartInfo(params string[] arguments)
        => Current.CreateStartInfo(arguments);

    internal static ProcessStartInfo CreateRestartStartInfo(string executable, string[] commandLine)
    {
        ProcessStartInfo start = ApplicationLaunch.Describe(executable, commandLine[0]).CreateStartInfo(commandLine.Skip(1));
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
