using System.Diagnostics;
using GitExtensions.Platform;
using GitExtensions.Platform.Host;

namespace GitUI.Compat;

/// <summary>
///  Resolves and launches host executables through Flatpak's explicitly granted host-command service.
/// </summary>
internal sealed class FlatpakHost
{
    internal static readonly FlatpakHost Default = new();

    private readonly IHostEnvironment? _testHost;

    private FlatpakHost()
    {
    }

    // parity-scaffolding: binds the host adapter to a portable process result in unit tests.
    internal FlatpakHost(Func<ProcessStartInfo, (int ExitCode, string Output, string Error)> query)
        => _testHost = new FlatpakHostEnvironment(Environment.GetEnvironmentVariable, (request, _) =>
        {
            (int exitCode, string output, string error) = query(request);
            return Task.FromResult(new HostQueryResult(exitCode, output, error));
        }, FlatpakHostEnvironment.SpawnPath);

    internal string? ResolveExecutable(string executable)
    {
#pragma warning disable VSTHRD002 // Host queries complete independently of the dispatcher.
        return (_testHost ?? AppPlatform.Host).LocateAsync(executable).GetAwaiter().GetResult()?.Executable;
#pragma warning restore VSTHRD002
    }

    internal static void ForwardToHost(ProcessStartInfo startInfo)
    {
        if (startInfo.Arguments.Length != 0)
        {
            throw new ArgumentException("Host launches require a separate argument vector.", nameof(startInfo));
        }

        FlatpakHostEnvironment host = new();
        ProcessStartInfo forwarded = host.CreateStartInfo(new HostProgram(startInfo.FileName), startInfo.ArgumentList,
            string.IsNullOrEmpty(startInfo.WorkingDirectory) ? null : startInfo.WorkingDirectory);
        startInfo.FileName = forwarded.FileName;
        startInfo.UseShellExecute = false;
        startInfo.ArgumentList.Clear();
        foreach (string argument in forwarded.ArgumentList)
        {
            startInfo.ArgumentList.Add(argument);
        }
    }

    internal static (int ExitCode, string Output, string Error) Query(ProcessStartInfo startInfo)
#pragma warning disable VSTHRD002 // Host queries do not capture an application dispatcher.
        => QueryAsync(startInfo).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002

    internal static async Task<(int ExitCode, string Output, string Error)> QueryAsync(ProcessStartInfo startInfo)
    {
        HostQueryResult result = await HostProcess.QueryAsync(startInfo, CancellationToken.None).ConfigureAwait(false);
        return (result.ExitCode, result.Output, result.Error);
    }
}
