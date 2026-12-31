using System.ComponentModel;
using System.Diagnostics;
using GitCommands.Git;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Git;

internal sealed record FlatpakGitMessages(string Missing, string Old, string Unavailable);

internal static class FlatpakGit
{
    private static Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> _query = FlatpakHost.QueryAsync;

    internal static string LauncherPath => Path.Combine(AppContext.BaseDirectory, "gitextensions-host-git");

    internal static string BundledPath => Path.Combine(AppContext.BaseDirectory, "git");

    internal static string? ApplicationId => Environment.GetEnvironmentVariable("FLATPAK_ID");

    internal static void InitializeEnvironment(FlatpakGitMessages messages)
    {
        Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_MIN_VERSION", GitVersion.LastSupportedVersion.ToString());
        Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_MISSING_MESSAGE", messages.Missing);
        Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_OLD_MESSAGE", messages.Old);
        Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_UNAVAILABLE_MESSAGE", messages.Unavailable);
        CredentialStorageSettings.InitializeEnvironment(Environment.SetEnvironmentVariable);
    }

    internal static void SetSelection(bool selected)
        => Environment.SetEnvironmentVariable("GITEXTENSIONS_HOST_GIT_SELECTED", selected ? "1" : "0");

    internal static Task<string?> GetFallbackMessageAsync(FlatpakGitMessages messages)
        => GetFallbackMessageAsync(_query, messages);

    internal static async Task<string?> GetFallbackMessageAsync(
        Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> query,
        FlatpakGitMessages messages)
    {
        const int gitMissing = 44;
        ProcessStartInfo request = new("/bin/sh");
        request.ArgumentList.Add("-c");
        request.ArgumentList.Add($"command -v git >/dev/null 2>&1 || exit {gitMissing}; exec git --version");
        FlatpakHost.ForwardToHost(request);
        try
        {
            (int exitCode, string output, _) = await query(request).ConfigureAwait(false);
            return exitCode switch
            {
                gitMissing => messages.Missing,
                0 => new GitVersion(output) < GitVersion.LastSupportedVersion ? messages.Old : null,
                _ => messages.Unavailable,
            };
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            Trace.TraceWarning(exception.ToString());
            return messages.Unavailable;
        }
    }

    internal static class TestAccessor
    {
        internal static Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> Query
        {
            get => _query;
            set => _query = value;
        }
    }
}
