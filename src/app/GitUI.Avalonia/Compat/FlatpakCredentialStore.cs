using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.Threading;

namespace GitUI.Compat;

/// <summary>
///  The Flatpak's built-in Git credential storage. Git runs it as a credential helper through
///  <c>GitExtensions.Avalonia --git-credential get|store|erase</c>. Credentials are kept in an
///  encrypted file in the application's data directory. The key is derived from the secret that
///  the desktop's Secret portal keeps for this application, so the host keyring stays out of
///  reach. Without a Secret portal, <c>git credential-cache</c> keeps the credentials in memory
///  while the application runs, and nothing is written to disk.
/// </summary>
public static class FlatpakCredentialStore
{
    public const string Command = "--git-credential";

    /// <summary>
    ///  The exit code of <c>probe</c> when no Secret portal supplies a key.
    /// </summary>
    internal const int UnavailableExitCode = 3;

    private const string FileName = "credentials";
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] FileHeader = [(byte)'G', (byte)'E', (byte)'C', (byte)'S', 1];
    private static readonly byte[] KeyPurpose = Encoding.ASCII.GetBytes("GitExtensions Flatpak Git credentials v1");
    private static readonly TimeSpan PortalTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SecretReadTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);

    private static Func<Task<byte[]?>> _retrieveSecret = RetrieveSecretAsync;
    private static Func<string> _directory = () => Path.Combine(GetXdgDirectory("XDG_DATA_HOME", ".local", "share"), "GitExtensions");
    private static Func<string, string, TextWriter, Task<int>> _credentialCache = RunCredentialCacheAsync;

    public static int Run(string action)
    {
        using StreamWriter output = new(Console.OpenStandardOutput(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { NewLine = "\n" };

        // Git runs the helper as a plain process, so no UI thread or shared task context exists yet.
        using JoinableTaskContext context = new();
        return context.Factory.Run(() => RunAsync(action, Console.In, output));
    }

    internal static async Task<int> RunAsync(string action, TextReader input, TextWriter output)
    {
        if (action is not ("get" or "store" or "erase" or "forget" or "probe"))
        {
            return 0;
        }

        if (action == "forget")
        {
            await ForgetAsync();
            await _credentialCache("exit", string.Empty, TextWriter.Null);
            return 0;
        }

        string request = action == "probe" ? string.Empty : await ReadRequestAsync(input);
        byte[]? secret = await _retrieveSecret();
        if (secret is null)
        {
            return action == "probe" ? UnavailableExitCode : await _credentialCache(action, request, output);
        }

        byte[] key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, KeySize, salt: [], info: KeyPurpose);
        CryptographicOperations.ZeroMemory(secret);
        try
        {
            if (action == "probe")
            {
                return 0;
            }

            Credential wanted = Credential.Parse(request);
            string directory = _directory();
            CreatePrivateDirectory(directory);
            using FileStream exclusive = await LockAsync(directory);
            string path = Path.Combine(directory, FileName);
            List<Credential>? stored = Load(path, key);
            switch (action)
            {
                case "get":
                    if (stored?.FirstOrDefault(credential => wanted.CanLookUp && Matches(wanted, credential) && !credential.IsExpired) is { } found)
                    {
                        await output.WriteAsync(found.FormatAnswer());
                        await output.FlushAsync();
                    }

                    break;

                case "store":
                    if (wanted.CanStore)
                    {
                        // Credentials that can no longer be decrypted, such as after a reinstall, are replaced.
                        List<Credential> updated = [wanted, .. (stored ?? []).Where(credential => !credential.IsExpired && !wanted.Identifies(credential))];
                        Save(path, key, updated);
                    }

                    break;

                case "erase":
                    if (wanted.CanLookUp && stored is not null)
                    {
                        List<Credential> kept = [.. stored.Where(credential => !Matches(wanted, credential)
                            || (wanted.Password is not null && wanted.Password != credential.Password))];
                        if (kept.Count != stored.Count)
                        {
                            Save(path, key, kept);
                        }
                    }

                    break;
            }

            return 0;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    ///  Matches the way Git's own stores do: every field the request names must be equal.
    /// </summary>
    private static bool Matches(Credential wanted, Credential stored)
        => (wanted.Protocol is null || wanted.Protocol == stored.Protocol)
            && (wanted.Host is null || wanted.Host == stored.Host)
            && (wanted.Path is null || wanted.Path == stored.Path)
            && (wanted.Username is null || wanted.Username == stored.Username);

    private static async Task<string> ReadRequestAsync(TextReader input)
    {
        StringBuilder request = new();
        while (await input.ReadLineAsync() is { Length: > 0 } line)
        {
            request.Append(line).Append('\n');
        }

        return request.ToString();
    }

    private static async Task ForgetAsync()
    {
        string directory = _directory();
        if (!Directory.Exists(directory))
        {
            return;
        }

        using FileStream exclusive = await LockAsync(directory);
        foreach (string name in new[] { FileName, FileName + ".new" })
        {
            File.Delete(Path.Combine(directory, name));
        }
    }

    private static List<Credential>? Load(string path, byte[] key)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        byte[] data = File.ReadAllBytes(path);
        int headerSize = FileHeader.Length + NonceSize + TagSize;
        if (data.Length < headerSize || !data.AsSpan(0, FileHeader.Length).SequenceEqual(FileHeader))
        {
            Trace.TraceWarning($"The built-in credential storage '{path}' has an unknown format.");
            return null;
        }

        byte[] text = new byte[data.Length - headerSize];
        try
        {
            using AesGcm cipher = new(key, TagSize);
            cipher.Decrypt(
                data.AsSpan(FileHeader.Length, NonceSize),
                data.AsSpan(headerSize),
                data.AsSpan(FileHeader.Length + NonceSize, TagSize),
                text,
                FileHeader);
            return [.. Encoding.UTF8.GetString(text).Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(Credential.Parse)];
        }
        catch (CryptographicException exception)
        {
            Trace.TraceWarning($"The built-in credential storage '{path}' cannot be decrypted with this installation's key: {exception.Message}");
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(text);
        }
    }

    private static void Save(string path, byte[] key, List<Credential> credentials)
    {
        byte[] text = Encoding.UTF8.GetBytes(string.Join("\n", credentials.Select(credential => credential.Format())));
        int headerSize = FileHeader.Length + NonceSize + TagSize;
        byte[] data = new byte[headerSize + text.Length];
        FileHeader.CopyTo(data, 0);
        Span<byte> nonce = data.AsSpan(FileHeader.Length, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        try
        {
            using AesGcm cipher = new(key, TagSize);
            cipher.Encrypt(nonce, text, data.AsSpan(headerSize), data.AsSpan(FileHeader.Length + NonceSize, TagSize), FileHeader);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(text);
        }

        // Replace the file in one step so a crash never leaves a partial store.
        string temporary = path + ".new";
        File.Delete(temporary);
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (FileStream stream = new(temporary, options))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    ///  Serializes concurrent Git processes, such as a background fetch beside a push.
    /// </summary>
    private static async Task<FileStream> LockAsync(string directory)
    {
        string path = Path.Combine(directory, FileName + ".lock");
        Stopwatch waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < LockTimeout)
            {
                await Task.Delay(50);
            }
        }
    }

    private static async Task<byte[]?> RetrieveSecretAsync()
    {
        try
        {
            using AnonymousPipeServerStream pipe = new(PipeDirection.In, HandleInheritability.None);
            bool retrieved = await XdgDesktopPortal.RetrieveSecretAsync(pipe.ClientSafePipeHandle, PortalTimeout);

            // The portal backend writes the secret and closes its end; ours must close for the read to end.
            pipe.DisposeLocalCopyOfClientHandle();
            if (!retrieved)
            {
                return null;
            }

            using MemoryStream secret = new();
            await pipe.CopyToAsync(secret).WaitAsync(SecretReadTimeout);
            return secret.Length > 0 ? secret.ToArray() : null;
        }
        catch (Exception exception)
        {
            Trace.TraceWarning($"No Secret portal supplied a key for the built-in credential storage: {exception.Message}");
            return null;
        }
    }

    private static async Task<int> RunCredentialCacheAsync(string action, string request, TextWriter output)
    {
        ProcessStartInfo start = new(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "libexec", "git-core", "git")))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("credential-cache");
        if (action != "exit")
        {
            start.ArgumentList.Add("--timeout=3600");
        }

        start.ArgumentList.Add($"--socket={Path.Combine(GetXdgDirectory("XDG_CACHE_HOME", ".cache"), "gitextensions", "credential-cache", "socket")}");
        start.ArgumentList.Add(action);
        using Process process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(request);
        process.StandardInput.Close();
        string answer = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        await output.WriteAsync(answer);
        await output.FlushAsync();
        return process.ExitCode;
    }

    private static string GetXdgDirectory(string variable, params string[] fallback)
        => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } directory
            ? directory
            : Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. fallback]);

    /// <summary>
    ///  One credential in Git's credential protocol form; also the storage format, one block per credential.
    /// </summary>
    private sealed record Credential(
        string? Protocol,
        string? Host,
        string? Path,
        string? Username,
        string? Password,
        string? PasswordExpiryUtc,
        string? OAuthRefreshToken)
    {
        internal bool CanLookUp => Protocol is not null && (Host is not null || Path is not null);

        internal bool CanStore => CanLookUp && Username is not null && Password is not null;

        internal bool IsExpired
            => long.TryParse(PasswordExpiryUtc, out long expiry) && expiry <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        internal static Credential Parse(string text)
        {
            Dictionary<string, string> fields = new(StringComparer.Ordinal);
            foreach (string line in text.Split('\n'))
            {
                int separator = line.IndexOf('=');
                if (separator > 0)
                {
                    fields[line[..separator]] = line[(separator + 1)..];
                }
            }

            return new(
                fields.GetValueOrDefault("protocol"),
                fields.GetValueOrDefault("host"),
                fields.GetValueOrDefault("path"),
                fields.GetValueOrDefault("username"),
                fields.GetValueOrDefault("password"),
                fields.GetValueOrDefault("password_expiry_utc"),
                fields.GetValueOrDefault("oauth_refresh_token"));
        }

        /// <summary>
        ///  Whether <paramref name="other"/> is the same account, so storing this one replaces it.
        /// </summary>
        internal bool Identifies(Credential other)
            => Protocol == other.Protocol && Host == other.Host && Path == other.Path && Username == other.Username;

        internal string Format()
            => Write(("protocol", Protocol), ("host", Host), ("path", Path), ("username", Username), ("password", Password),
                ("password_expiry_utc", PasswordExpiryUtc), ("oauth_refresh_token", OAuthRefreshToken));

        internal string FormatAnswer()
            => Write(("username", Username), ("password", Password), ("password_expiry_utc", PasswordExpiryUtc),
                ("oauth_refresh_token", OAuthRefreshToken));

        private static string Write(params (string Name, string? Value)[] fields)
        {
            StringBuilder text = new();
            foreach ((string name, string? value) in fields)
            {
                if (value is not null)
                {
                    text.Append(name).Append('=').Append(value).Append('\n');
                }
            }

            return text.ToString();
        }
    }

    // parity-scaffolding: substitutes the portal, the storage directory and the in-memory cache in tests.
    internal static class TestAccessor
    {
        internal static Func<Task<byte[]?>> RetrieveSecret
        {
            get => _retrieveSecret;
            set => _retrieveSecret = value;
        }

        internal static Func<string> Directory
        {
            get => _directory;
            set => _directory = value;
        }

        internal static Func<string, string, TextWriter, Task<int>> CredentialCache
        {
            get => _credentialCache;
            set => _credentialCache = value;
        }
    }
}
