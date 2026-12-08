using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Native;

internal static partial class LibSecret
{
    internal const string Library = "libsecret-1.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private const string GObject = "libgobject-2.0.so.0";

    internal const int DontMatchSchemaName = 1 << 1;
    internal const int StringAttribute = 0;
    internal const int IntegerAttribute = 1;

    [Flags]
    internal enum SearchFlags
    {
        All = 1 << 1,
        Unlock = 1 << 2,
        LoadSecrets = 1 << 3,
    }

    [LibraryImport(Library, EntryPoint = "secret_schema_newv", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint CreateSchema(string name, int flags, nint attributes);

    [LibraryImport(Library, EntryPoint = "secret_schema_unref")]
    internal static partial void FreeSchema(nint schema);

    [LibraryImport(Library, EntryPoint = "secret_password_searchv_sync")]
    internal static partial nint Search(nint schema, nint attributes, SearchFlags flags, nint cancellable, out nint error);

    [LibraryImport(Library, EntryPoint = "secret_password_storev_sync", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int Store(nint schema, nint attributes, nint collection, string label, nint password, nint cancellable, out nint error);

    [LibraryImport(Library, EntryPoint = "secret_password_clearv_sync")]
    internal static partial int Clear(nint schema, nint attributes, nint cancellable, out nint error);

    [LibraryImport(Library, EntryPoint = "secret_retrievable_get_attributes")]
    internal static partial nint GetAttributes(nint item);

    [LibraryImport(Library, EntryPoint = "secret_retrievable_retrieve_secret_sync")]
    internal static partial nint RetrieveSecret(nint item, nint cancellable, out nint error);

    [LibraryImport(Library, EntryPoint = "secret_value_get_text")]
    internal static partial nint GetText(nint secret);

    [LibraryImport(Library, EntryPoint = "secret_value_unref")]
    internal static partial void FreeValue(nint secret);

    [LibraryImport(Library, EntryPoint = "secret_item_get_type")]
    internal static partial nuint GetItemType();

    [LibraryImport(Library, EntryPoint = "secret_item_get_locked")]
    internal static partial int IsLocked(nint item);

    [LibraryImport(GObject, EntryPoint = "g_type_check_instance_is_a")]
    internal static partial int IsInstance(nint instance, nuint type);

    [LibraryImport(Glib, EntryPoint = "g_hash_table_new_full")]
    internal static unsafe partial nint CreateTable(
        delegate* unmanaged[Cdecl]<nint, uint> hash, delegate* unmanaged[Cdecl]<nint, nint, int> equal,
        delegate* unmanaged[Cdecl]<nint, void> freeKey, delegate* unmanaged[Cdecl]<nint, void> freeValue);

    [LibraryImport(Glib, EntryPoint = "g_hash_table_insert")]
    internal static partial int Insert(nint table, nint key, nint value);

    [LibraryImport(Glib, EntryPoint = "g_hash_table_lookup", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint Lookup(nint table, string key);

    [LibraryImport(Glib, EntryPoint = "g_hash_table_size")]
    internal static partial uint GetTableSize(nint table);

    [LibraryImport(Glib, EntryPoint = "g_hash_table_unref")]
    internal static partial void FreeTable(nint table);

    [LibraryImport(Glib, EntryPoint = "g_strdup", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint DuplicateString(string value);

    [LibraryImport(Glib, EntryPoint = "g_list_free_full")]
    internal static unsafe partial void FreeList(nint list, delegate* unmanaged[Cdecl]<nint, void> freeItem);

    [LibraryImport(Glib, EntryPoint = "g_error_free")]
    internal static partial void FreeError(nint error);
}
