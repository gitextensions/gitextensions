using System.Diagnostics;

namespace GitExtensions.Platform.Host;

/// <summary>
///  The result of a short host command whose output is read completely.
/// </summary>
public readonly record struct HostQueryResult(int ExitCode, string Output, string Error);

/// <summary>
///  Runs a short command and returns its exit code and output.
/// </summary>
public delegate Task<HostQueryResult> HostQuery(ProcessStartInfo startInfo, CancellationToken cancellationToken);

internal static class HostProcess
{
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///  Runs <paramref name="startInfo"/> without a window, reading both output streams, and stops its process tree when
    ///  it does not finish within <see cref="QueryTimeout"/>.
    /// </summary>
    internal static async Task<HostQueryResult> QueryAsync(ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;
        using Process process = Process.Start(startInfo) ?? throw new HostUnavailableException($"{startInfo.FileName} could not start.");
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(QueryTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new HostUnavailableException($"{startInfo.FileName} did not respond.");
        }

        return new HostQueryResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    internal static HashSet<string> ParseLines(string text)
        => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
}
