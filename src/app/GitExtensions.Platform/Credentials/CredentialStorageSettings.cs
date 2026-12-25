using System.ComponentModel;
using System.Diagnostics;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Credentials;

internal sealed record CredentialStatusMessages(
    string NoHostCredentialHelper,
    string HostCredentialsUnavailable,
    string LibSecretMissing,
    string KeyringUnavailable);

/// <summary>
///  Manages the Linux preference for Git's configured helpers or libsecret and checks their availability.
/// </summary>
internal static class CredentialStorageSettings
{
    internal const string StoreEnvironmentVariable = "GITEXTENSIONS_CREDENTIAL_STORE";
    private const int HostGitMissingExitCode = 44;
    private const int HostHelperMissingExitCode = 45;

    private static Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> _query = FlatpakHost.QueryAsync;
    private static Func<string, Task<int>> _store = CredentialHelperApplication.RunSettingsActionAsync;
    private static Task<bool>? _hostAccess;

    /// <summary>
    ///  Whether Git uses libsecret for built-in credential storage.
    /// </summary>
    internal static BooleanSetting UseBuiltInStorage { get; } = new(new AppSettingsPath("Credentials"), nameof(UseBuiltInStorage), defaultValue: false);

    internal static void InitializeEnvironment(Action<string, string?> setEnvironment)
        => setEnvironment(StoreEnvironmentVariable, UseBuiltInStorage.Value ? "builtin" : "host");

    /// <summary>
    ///  Checks once per session whether the host-command service answers. The user can withdraw
    ///  the permission with <c>flatpak override --no-talk-name=org.freedesktop.Flatpak</c>.
    /// </summary>
    internal static Task<bool> HasHostAccessAsync()
        => _hostAccess ??= Task.Run(() => ProbeHostAccessAsync(_query));

    internal static async Task<bool> ProbeHostAccessAsync(Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> query)
    {
        ProcessStartInfo request = new("/bin/true");
        FlatpakHost.ForwardToHost(request);
        try
        {
            (int exitCode, _, _) = await query(request);
            return exitCode == 0;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            Trace.TraceWarning(exception.ToString());
            return false;
        }
    }

    /// <summary>
    ///  Describes what the selected storage will actually do, or returns null when it works as chosen.
    /// </summary>
    internal static async Task<string?> GetStatusAsync(bool builtInStorage, CredentialStatusMessages messages)
    {
        string? hostStatus = null;
        if (!builtInStorage)
        {
            hostStatus = await GetHostStatusAsync(_query, await HasHostAccessAsync(), messages);
            if (hostStatus is null)
            {
                return null;
            }
        }

        string? storeStatus = await GetStoreStatusAsync(_store, messages);
        return hostStatus is null ? storeStatus : storeStatus is null ? hostStatus : $"{hostStatus} {storeStatus}";
    }

    internal static async Task<string?> GetHostStatusAsync(
        Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> query,
        bool hostAccess,
        CredentialStatusMessages messages)
    {
        if (!hostAccess)
        {
            return messages.HostCredentialsUnavailable;
        }

        // Matches the wrappers: any non-empty credential.helper or credential.<url>.helper counts.
        ProcessStartInfo request = new("/bin/sh");
        request.ArgumentList.Add("-c");
        request.ArgumentList.Add($"command -v git >/dev/null 2>&1 || exit {HostGitMissingExitCode}; "
            + $"git config --get-regexp '^credential\\..*helper$' 2>/dev/null | grep -q '^[^ ]* .' || exit {HostHelperMissingExitCode}");
        FlatpakHost.ForwardToHost(request);
        try
        {
            (int exitCode, _, _) = await query(request);
            return exitCode switch
            {
                0 => null,
                HostGitMissingExitCode or HostHelperMissingExitCode => messages.NoHostCredentialHelper,
                _ => messages.HostCredentialsUnavailable,
            };
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or PlatformNotSupportedException)
        {
            Trace.TraceWarning(exception.ToString());
            return messages.HostCredentialsUnavailable;
        }
    }

    internal static Task<string?> GetSystemStatusAsync(bool builtIn, CredentialStatusMessages messages)
        => builtIn ? GetStoreStatusAsync(_store, messages) : Task.FromResult<string?>(null);

    internal static async Task<string?> GetStoreStatusAsync(Func<string, Task<int>> store, CredentialStatusMessages messages)
    {
        try
        {
            return (CredentialStoreStatus)await store("probe") switch
            {
                CredentialStoreStatus.Available => null,
                CredentialStoreStatus.LibraryUnavailable => messages.LibSecretMissing,
                _ => messages.KeyringUnavailable,
            };
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Trace.TraceWarning(exception.ToString());
            return messages.KeyringUnavailable;
        }
    }

    /// <summary>
    ///  Erases every credential in the built-in storage. Host helpers are not touched.
    /// </summary>
    internal static async Task<bool> ForgetBuiltInCredentialsAsync()
    {
        try
        {
            return await _store("forget") == 0;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning(exception.ToString());
            return false;
        }
    }

    // parity-scaffolding: substitutes only host and storage answers for settings wiring tests.
    internal static class TestAccessor
    {
        internal static Func<string, Task<int>> Store
        {
            get => _store;
            set => _store = value;
        }

        internal static Func<ProcessStartInfo, Task<(int ExitCode, string Output, string Error)>> Query
        {
            get => _query;
            set
            {
                _query = value;
                _hostAccess = null;
            }
        }
    }
}
