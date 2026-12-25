using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using GitExtensions.Platform.Desktop;
using GitExtensions.Platform.Native;
using Microsoft.Win32.SafeHandles;

namespace GitExtensions.Platform.Credentials;

/// <summary>
///  Stores Git credentials through libsecret's selected Linux keyring backend.
/// </summary>
public sealed class LibSecretCredentialStore : ICredentialStore, IDisposable
{
    private const string SchemaName = "org.git.Password";
    private const string Account = "user";
    private const string Object = "object";
    private const string Protocol = "protocol";
    private const string Port = "port";
    private const string Server = "server";
    private const string Marker = "gitextensions";
    private const string MarkerValue = "1";
    private const string ExpiryPrefix = "password_expiry_utc=";
    private const string RefreshPrefix = "oauth_refresh_token=";

    private readonly SchemaHandle? _schema;

    public LibSecretCredentialStore()
        : this(LibSecret.Library)
    {
    }

    private LibSecretCredentialStore(string library)
    {
        if (!OperatingSystem.IsLinux() || !NativeLibrary.TryLoad(library, typeof(LibSecret).Assembly, searchPath: null, out nint handle))
        {
            return;
        }

        try
        {
            _schema = CreateSchema();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // A minimal runtime can have the library but lack one of its required exports.
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    public IReadOnlyList<GitCredential> Get(GitCredential request, bool mayUnlock)
    {
        if (!request.CanLookUp || _schema is null || !CanAccess(mayUnlock))
        {
            return [];
        }

        try
        {
            using AttributeTable query = new(GetAttributes(request));
            using ItemList list = Search(_schema.DangerousGetHandle(), query.Handle, mayUnlock);
            List<GitCredential> matches = [];
            foreach (nint item in list.Items)
            {
                if (ReadSecret(item) is not { } text)
                {
                    continue;
                }

                using AttributeTable attributes = new(LibSecret.GetAttributes(item));
                matches.Add(ToCredential(attributes.Handle, text));
            }

            return matches;
        }
        catch (KeyringUnavailableException)
        {
            return [];
        }
    }

    public unsafe void Store(GitCredential credential, bool mayUnlock)
    {
        if (!credential.CanStore || _schema is null || !mayUnlock)
        {
            return;
        }

        Dictionary<string, string> fields = GetAttributes(credential);
        fields.Add(Marker, MarkerValue);
        using AttributeTable attributes = new(fields);
        string label = $"Git: {credential.Protocol}://{credential.Host}/{credential.Path}";
        string text = EncodeSecret(credential);
        nint password = Marshal.StringToCoTaskMemUTF8(text);
        try
        {
            _ = LibSecret.Store(_schema.DangerousGetHandle(), attributes.Handle, 0, label, password, 0, out nint error);
            if (error != 0)
            {
                LibSecret.FreeError(error);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(new Span<byte>((void*)password, Encoding.UTF8.GetByteCount(text) + 1));
            Marshal.FreeCoTaskMem(password);
        }
    }

    public void Erase(GitCredential request, bool mayUnlock)
    {
        if (!request.CanLookUp || _schema is null || !CanAccess(mayUnlock))
        {
            return;
        }

        try
        {
            using AttributeTable query = new(GetAttributes(request));
            if (request.Password is null)
            {
                _ = Clear(_schema.DangerousGetHandle(), query.Handle);
                return;
            }

            using ItemList matches = Search(_schema.DangerousGetHandle(), query.Handle, mayUnlock);
            foreach (nint item in matches.Items)
            {
                if (!PasswordMatches(item, request.Password))
                {
                    continue;
                }

                using AttributeTable exact = new(LibSecret.GetAttributes(item));
                if (LibSecret.GetTableSize(exact.Handle) == 0)
                {
                    continue;
                }

                // Attribute matching is a subset operation. Clear only when every unlocked
                // item covered by the concrete filter has the password Git rejected.
                using ItemList collisions = Search(0, exact.Handle, mayUnlock: false);
                if (collisions.Items.All(candidate => IsLocked(candidate) || PasswordMatches(candidate, request.Password)))
                {
                    _ = Clear(0, exact.Handle);
                }
            }
        }
        catch (KeyringUnavailableException)
        {
        }
    }

    public bool ForgetOwn()
    {
        if (_schema is null)
        {
            return false;
        }

        try
        {
            using AttributeTable filter = new(new Dictionary<string, string> { [Marker] = MarkerValue });

            // The search unlocks marked items before Clear, which only deletes unlocked items.
            using ItemList items = Search(_schema.DangerousGetHandle(), filter.Handle, mayUnlock: true);
            _ = Clear(_schema.DangerousGetHandle(), filter.Handle);
            using ItemList remaining = Search(_schema.DangerousGetHandle(), filter.Handle, mayUnlock: false);
            return !remaining.Items.Any();
        }
        catch (KeyringUnavailableException)
        {
            return false;
        }
    }

    public CredentialStoreStatus Probe()
    {
        if (_schema is null)
        {
            return CredentialStoreStatus.LibraryUnavailable;
        }

        // Opening the Flatpak backend itself calls RetrieveSecret, even for a metadata-only search.
        if (AppPlatform.IsFlatpak)
        {
#pragma warning disable VSTHRD002 // The synchronous helper runs on its own process main thread.
            return XdgDesktopPortal.HasSecretPortalAsync().GetAwaiter().GetResult()
                ? CredentialStoreStatus.Available
                : CredentialStoreStatus.KeyringUnavailable;
#pragma warning restore VSTHRD002
        }

        try
        {
            using AttributeTable filter = new(new Dictionary<string, string> { [Marker] = MarkerValue });
            using ItemList matches = Search(_schema.DangerousGetHandle(), filter.Handle, mayUnlock: false, loadSecrets: false);
            return CredentialStoreStatus.Available;
        }
        catch (KeyringUnavailableException)
        {
            return CredentialStoreStatus.KeyringUnavailable;
        }
    }

    internal static async Task<bool> HasSandboxCredentialsAsync()
    {
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return await HasMarkedItemsAsync(Path.Combine(data, "keyrings", "default.keyring")).ConfigureAwait(false);
    }

    private static async Task<bool> HasMarkedItemsAsync(string path)
    {
        // libsecret's file backend keeps attribute names in clear text. Only look for our
        // marker name, never open the backend or infer occupancy from a version-specific file size.
        try
        {
            if (!File.Exists(path))
            {
                return false;
            }

            byte[] file = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            return file.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Marker + "\0")) >= 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Dispose() => _schema?.Dispose();

    // libsecret's Flatpak backend asks the portal for its master password when opened,
    // before the search flags apply. Only an interactive request can do that.
    private static bool CanAccess(bool mayUnlock)
        => mayUnlock || !AppPlatform.IsFlatpak;

    private static bool Clear(nint schema, nint attributes)
    {
        if (LibSecret.GetTableSize(attributes) == 0)
        {
            throw new ArgumentException("Credential removal needs a non-empty filter.", nameof(attributes));
        }

        int cleared = LibSecret.Clear(schema, attributes, 0, out nint error);
        CheckError(error);
        return cleared != 0;
    }

    private static SchemaHandle CreateSchema()
    {
        using AttributeTable types = new(freeValues: false);
        foreach (string name in new[] { Account, Object, Protocol, Server, Marker })
        {
            types.Add(name, LibSecret.StringAttribute);
        }

        types.Add(Port, LibSecret.IntegerAttribute);
        return new SchemaHandle(LibSecret.CreateSchema(SchemaName, LibSecret.DontMatchSchemaName, types.Handle));
    }

    private static Dictionary<string, string> GetAttributes(GitCredential credential)
    {
        Dictionary<string, string> attributes = new(StringComparer.Ordinal);
        AddAttribute(attributes, Account, credential.Username);
        AddAttribute(attributes, Object, credential.Path);
        AddAttribute(attributes, Protocol, credential.Protocol);
        string? host = credential.Host;
        if (host is not null)
        {
            int separator = host.LastIndexOf(':');
            if (separator > host.LastIndexOf(']') && separator >= 0
                && ushort.TryParse(host.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out ushort port))
            {
                if (port != 0)
                {
                    attributes.Add(Port, port.ToString(CultureInfo.InvariantCulture));
                }

                host = host[..separator];
            }
        }

        AddAttribute(attributes, Server, host);
        return attributes;
    }

    private static void AddAttribute(Dictionary<string, string> attributes, string name, string? value)
    {
        if (value is not null)
        {
            attributes.Add(name, value);
        }
    }

    private static string EncodeSecret(GitCredential credential)
    {
        StringBuilder text = new(credential.Password);
        if (credential.PasswordExpiryUtc is not null)
        {
            text.Append('\n').Append(ExpiryPrefix).Append(credential.PasswordExpiryUtc);
        }

        if (credential.OAuthRefreshToken is not null)
        {
            text.Append('\n').Append(RefreshPrefix).Append(credential.OAuthRefreshToken);
        }

        return text.ToString();
    }

    private static GitCredential ToCredential(nint attributes, string text)
    {
        string? host = GetAttribute(attributes, Server);
        if (host is not null && GetAttribute(attributes, Port) is { } port)
        {
            host += ":" + port;
        }

        string[] fields = text.Split('\n');
        string? expiry = ReadField(fields, ExpiryPrefix);
        string? refresh = ReadField(fields, RefreshPrefix);
        return new(GetAttribute(attributes, Protocol), host, GetAttribute(attributes, Object),
            GetAttribute(attributes, Account), fields[0], expiry, refresh);
    }

    private static string? ReadField(string[] fields, string prefix)
        => fields.Skip(1).LastOrDefault(field => field.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];

    private static string? GetAttribute(nint attributes, string name)
        => Marshal.PtrToStringUTF8(LibSecret.Lookup(attributes, name));

    private static bool IsLocked(nint item)
        => LibSecret.IsInstance(item, LibSecret.GetItemType()) != 0 && LibSecret.IsLocked(item) != 0;

    private static bool PasswordMatches(nint item, string expected)
    {
        string? text = ReadSecret(item);
        if (text is null)
        {
            return false;
        }

        int end = text.IndexOf('\n');
        return expected.AsSpan().SequenceEqual(end < 0 ? text.AsSpan() : text.AsSpan(0, end));
    }

    private static string? ReadSecret(nint item)
    {
        if (IsLocked(item))
        {
            return null;
        }

        nint secret = LibSecret.RetrieveSecret(item, 0, out nint error);
        try
        {
            CheckError(error);
            return secret == 0 ? null : Marshal.PtrToStringUTF8(LibSecret.GetText(secret));
        }
        finally
        {
            if (secret != 0)
            {
                // SecretValue owns and wipes its native secret buffer once its final reference is released.
                LibSecret.FreeValue(secret);
            }
        }
    }

    private static ItemList Search(nint schema, nint filter, bool mayUnlock, bool loadSecrets = true)
    {
        if (LibSecret.GetTableSize(filter) == 0)
        {
            throw new ArgumentException("Credential search needs a non-empty filter.", nameof(filter));
        }

        LibSecret.SearchFlags flags = LibSecret.SearchFlags.All;
        if (loadSecrets)
        {
            flags |= LibSecret.SearchFlags.LoadSecrets;
        }

        if (mayUnlock)
        {
            flags |= LibSecret.SearchFlags.Unlock;
        }

        ItemList items = new(LibSecret.Search(schema, filter, flags, 0, out nint error));
        if (error != 0)
        {
            items.Dispose();
            CheckError(error);
        }

        return items;
    }

    private static void CheckError(nint error)
    {
        if (error != 0)
        {
            LibSecret.FreeError(error);
            throw new KeyringUnavailableException();
        }
    }

    internal static class TestAccessor
    {
        internal static Task<bool> HasMarkedItemsAsync(string path) => LibSecretCredentialStore.HasMarkedItemsAsync(path);

        internal static LibSecretCredentialStore CreateWithLibrary(string library) => new(library);

        internal static bool ClearEmptyFilter()
        {
            using AttributeTable filter = new();
            return Clear(0, filter.Handle);
        }
    }

    private sealed class KeyringUnavailableException : Exception
    {
    }

    private sealed class SchemaHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal SchemaHandle(nint schema)
            : base(ownsHandle: true)
            => SetHandle(schema);

        protected override bool ReleaseHandle()
        {
            LibSecret.FreeSchema(handle);
            return true;
        }
    }

    private sealed unsafe class AttributeTable : IDisposable
    {
        private const string Glib = "libglib-2.0.so.0";
        private static readonly nint _glib = NativeLibrary.Load(Glib);
        private static readonly delegate* unmanaged[Cdecl]<nint, uint> _hash = (delegate* unmanaged[Cdecl]<nint, uint>)NativeLibrary.GetExport(_glib, "g_str_hash");
        private static readonly delegate* unmanaged[Cdecl]<nint, nint, int> _equal = (delegate* unmanaged[Cdecl]<nint, nint, int>)NativeLibrary.GetExport(_glib, "g_str_equal");
        private static readonly delegate* unmanaged[Cdecl]<nint, void> _free = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(_glib, "g_free");

        internal AttributeTable(bool freeValues = true)
            : this(LibSecret.CreateTable(_hash, _equal, _free, freeValues ? _free : null))
        {
        }

        internal AttributeTable(IReadOnlyDictionary<string, string> fields)
            : this()
        {
            foreach ((string name, string value) in fields)
            {
                Add(name, LibSecret.DuplicateString(value));
            }
        }

        internal AttributeTable(nint handle) => Handle = handle;

        internal nint Handle { get; }

        internal void Add(string name, nint value)
            => LibSecret.Insert(Handle, LibSecret.DuplicateString(name), value);

        public void Dispose() => LibSecret.FreeTable(Handle);
    }

    private sealed unsafe class ItemList(nint list) : IDisposable
    {
        private static readonly nint _gObject = NativeLibrary.Load("libgobject-2.0.so.0");
        private static readonly delegate* unmanaged[Cdecl]<nint, void> _unref = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(_gObject, "g_object_unref");

        internal IEnumerable<nint> Items
        {
            get
            {
                for (nint node = list; node != 0; node = Marshal.ReadIntPtr(node, IntPtr.Size))
                {
                    yield return Marshal.ReadIntPtr(node);
                }
            }
        }

        public void Dispose() => LibSecret.FreeList(list, _unref);
    }
}
