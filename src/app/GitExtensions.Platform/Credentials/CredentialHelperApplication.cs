using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Credentials;

/// <summary>
///  Runs the system credential helper outside the desktop application process.
/// </summary>
public static class CredentialHelperApplication
{
    private static readonly TimeSpan _fileLockTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    ///  Performs one action on the main thread of the Linux helper process.
    /// </summary>
    public static int Run(string action)
        => Run(action, confirmFallback: null);

    internal static int Run(string action, Func<bool>? confirmFallback)
    {
        if (!OperatingSystem.IsLinux())
        {
            return (int)CredentialStoreStatus.KeyringUnavailable;
        }

        if (action is not ("get" or "store" or "erase" or "forget" or "probe"))
        {
            return 0;
        }

        try
        {
            bool mayUnlock = Environment.GetEnvironmentVariable(GitProcessEnvironment.MayUnlockKeyring) != "0";
            GitCredential? pending = null;
            if (confirmFallback is not null && action == "store")
            {
                pending = GitCredentialProtocol.Read(Console.In);
                if (!mayUnlock || pending is not { CanLookUp: true, CanStore: true } || !AppPlatform.IsFlatpak)
                {
                    return 0;
                }

                // Git approves again after a successful read. Avoid rewriting an unchanged entry
                // and release the transaction lock before waiting for the user.
                using (AcquireFileLock())
                using (LibSecretCredentialStore existing = new())
                {
                    if (existing.Get(pending, mayUnlock).Contains(pending))
                    {
                        return 0;
                    }
                }

                if (!confirmFallback())
                {
                    return 0;
                }
            }

            using FileStream? exclusive = AppPlatform.IsFlatpak || Environment.GetEnvironmentVariable("SECRET_BACKEND") == "file"
                ? AcquireFileLock()
                : null;

            if (AppPlatform.IsFlatpak)
            {
                RemoveLegacyStore();
            }

            using LibSecretCredentialStore store = new();
            CredentialService service = new(store);
            return pending is null
                ? service.Run(action, Console.In, Console.Out, mayUnlock)
                : service.Run(action, pending, Console.Out, mayUnlock);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("The Git credential keyring could not be accessed.");
            return action == "probe" ? (int)CredentialStoreStatus.KeyringUnavailable : action == "forget" ? 1 : 0;
        }
    }

    /// <summary>
    ///  Launches a separate application process for a Settings probe or forget action.
    /// </summary>
    public static async Task<int> RunSettingsActionAsync(string action)
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != "GitExtensions.Avalonia")
        {
            return (int)CredentialStoreStatus.KeyringUnavailable;
        }

        string? executable = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            return (int)CredentialStoreStatus.KeyringUnavailable;
        }

        ProcessStartInfo request = ApplicationLaunch.Describe(executable, Assembly.GetEntryAssembly()?.Location)
            .CreateStartInfo([CredentialService.Command, action]);
        HostQueryResult result = await HostProcess.QueryAsync(request, CancellationToken.None).ConfigureAwait(false);
        return result.ExitCode;
    }

    [SupportedOSPlatform("linux")]
    private static FileStream AcquireFileLock()
    {
        const UnixFileMode directoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        string cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        string directory = Path.Combine(cache, "GitExtensions");
        Directory.CreateDirectory(directory, directoryMode);
        string path = Path.Combine(directory, "keyring.lock");
        Stopwatch waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                // The Flatpak runtime's libsecret predates locking of the whole file-backed transaction.
                return new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.ReadWrite,
                    Share = FileShare.None,
                    UnixCreateMode = fileMode,
                });
            }
            catch (IOException) when (waited.Elapsed < _fileLockTimeout)
            {
                Thread.Sleep(40);
            }
        }
    }

    private static void RemoveLegacyStore()
    {
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        string directory = Path.Combine(data, "GitExtensions");
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string name in new[] { "credentials", "credentials.lock", "credentials.new" })
        {
            File.Delete(Path.Combine(directory, name));
        }
    }
}
