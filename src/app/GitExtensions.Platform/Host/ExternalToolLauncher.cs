using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using GitCommands;
using GitExtensions.Extensibility;

namespace GitExtensions.Platform.Host;

/// <summary>
///  Retains native process argument handling while crossing the explicitly granted Flatpak host boundary.
/// </summary>
public sealed class ExternalToolLauncher
{
    private static ExternalToolLauncher _current = new();
    private readonly Func<bool> _isFlatpak;
    private readonly Func<string, string?> _resolveHost;
    private readonly Func<string, string, IExecutable> _createExecutable;
    private readonly Func<ProcessStartInfo, Process?> _startProcess;

    public ExternalToolLauncher()
        : this(static () => AppPlatform.IsFlatpak, ResolveHostExecutable,
            (command, directory) => new Executable(command, directory))
    {
    }

    internal ExternalToolLauncher(Func<bool> isFlatpak, Func<string, string?> resolveHost,
        Func<string, string, IExecutable> createExecutable,
        Func<ProcessStartInfo, Process?>? startProcess = null)
    {
        _isFlatpak = isFlatpak;
        _resolveHost = resolveHost;
        _createExecutable = createExecutable;
        _startProcess = startProcess ?? Process.Start;
    }

    public static ExternalToolLauncher Current => _current;

    public Process? Start(ProcessStartInfo startInfo)
        => _startProcess(startInfo);

    public bool TryFindFullPath([NotNullWhen(true)] string? command, [NotNullWhen(true)] out string? path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        if (!_isFlatpak())
        {
            return PathUtil.TryFindFullPath(command, out path);
        }

        if (Environment.GetEnvironmentVariable(FlatpakToolEnvironment.ErrorVariable) is string error)
        {
            throw new PlatformNotSupportedException(error);
        }

        path = _resolveHost(command);
        return path is not null;
    }

    public ProcessStartInfo CreateStartInfo(string command, string arguments, string workingDirectory)
    {
        (string executable, string translatedArguments) = PrepareLaunch(command, arguments);
        return new ProcessStartInfo(executable, translatedArguments)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };
    }

    internal async Task<ExecutionResult> ExecuteAsync(string command, string workingDirectory, string arguments)
    {
        const string started = "gitextensions-host-tool:started";
        (string executable, string translatedArguments) = PrepareLaunch(command, arguments);
        bool host = _isFlatpak();
        IExecutable tool = _createExecutable(executable, workingDirectory);
        string request = host ? "--report-start " + translatedArguments : translatedArguments;
        ExecutionResult result = await tool.ExecuteAsync(request, throwOnErrorExit: false).ConfigureAwait(false);
        if (!host)
        {
            return result;
        }

        // The host reports startup before invoking the child. Subsequent exit codes belong to the child.
        using StringReader error = new(result.StandardError);
        if (await error.ReadLineAsync().ConfigureAwait(false) != started)
        {
            throw new PlatformNotSupportedException(result.AllOutput);
        }

        return new ExecutionResult(tool, translatedArguments, result.StandardOutput, await error.ReadToEndAsync().ConfigureAwait(false), result.ExitCode);
    }

    public string ShareDirectory(string path)
    {
        IHostEnvironment host = AppPlatform.Host;
        if (host.HostPath(path) is string hostPath)
        {
            return hostPath;
        }

        throw new HostUnavailableException($"The host cannot see the directory {path}.");
    }

    private static string? ResolveHostExecutable(string executable)
    {
#pragma warning disable VSTHRD002 // Host queries do not capture an application dispatcher.
        return AppPlatform.Host.LocateAsync(executable).GetAwaiter().GetResult()?.Executable;
#pragma warning restore VSTHRD002
    }

    private (string Executable, string Arguments) PrepareLaunch(string command, string arguments)
    {
        if (!_isFlatpak())
        {
            return (command, arguments);
        }

        if (!TryFindFullPath(command, out string? path))
        {
            throw new FileNotFoundException("The configured host tool was not found.", command);
        }

        return (Path.Combine(AppContext.BaseDirectory, "gitextensions-host-tool"), path!.Quote() + " " + arguments);
    }

    // parity-scaffolding: substitutes only the host/process boundaries while exercising actual dialog command routing.
    internal static class TestAccessor
    {
        internal static ExternalToolLauncher Current
        {
            get => _current;
            set => _current = value;
        }
    }
}
