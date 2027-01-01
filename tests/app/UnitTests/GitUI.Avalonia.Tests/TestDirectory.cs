using System.Reflection;
using GitCommands.Settings;
using GitCommands.Utils;

namespace GitExtensionsTests;

internal static class TestDirectory
{
    private static readonly FieldInfo SettingsCacheMap = typeof(WeakRefCache).GetField("_weakMap", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingFieldException(typeof(WeakRefCache).FullName, "_weakMap");

    private static readonly FieldInfo SettingsCacheLock = typeof(WeakRefCache).GetField("_weakMapLock", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingFieldException(typeof(WeakRefCache).FullName, "_weakMapLock");

    public static void Delete(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        DisposeSettingsCaches(path);

        if (!OperatingSystem.IsWindows())
        {
            Directory.Delete(path, recursive: true);
            return;
        }

        const int maximumAttempts = 30;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (UnauthorizedAccessException) when (attempt < maximumAttempts)
            {
                ClearReadOnlyAttributes(path);
            }
            catch (IOException) when (attempt < maximumAttempts)
            {
            }

            Thread.Sleep(20 * attempt);
        }
    }

    /// <summary>
    ///  Disposes the shared settings caches of the repositories under <paramref name="path"/> before it is deleted.
    /// </summary>
    /// <remarks>
    ///  Each cache watches its directory. On Linux, .NET never releases the inotify instance of a watcher whose
    ///  directory was deleted first, even on dispose, and a test host that reaches the per-user inotify limit
    ///  silently runs every later watcher disabled. GitModuleTestHelper.Dispose also disposes the local cache before deletion.
    /// </remarks>
    internal static void DisposeSettingsCaches(string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        List<FileSettingsCache> caches = [];
        Dictionary<string, WeakReference> map = (Dictionary<string, WeakReference>)SettingsCacheMap.GetValue(WeakRefCache.Default)!;
        lock ((Lock)SettingsCacheLock.GetValue(WeakRefCache.Default)!)
        {
            foreach (WeakReference entry in map.Values)
            {
                if (entry.Target is FileSettingsCache cache && Path.GetFullPath(cache.SettingsFilePath).StartsWith(root, comparison))
                {
                    caches.Add(cache);
                }
            }
        }

        foreach (FileSettingsCache cache in caches)
        {
            cache.Dispose();
        }
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        EnumerationOptions options = new()
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            RecurseSubdirectories = true,
        };

        foreach (string file in Directory.EnumerateFiles(path, "*", options))
        {
            FileAttributes attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }
    }
}
