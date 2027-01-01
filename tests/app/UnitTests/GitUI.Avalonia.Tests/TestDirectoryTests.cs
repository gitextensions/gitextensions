using GitCommands.Settings;

namespace GitExtensionsTests;

[NonParallelizable]
public sealed class TestDirectoryTests
{
    [Test]
    public void Delete_should_dispose_the_settings_caches_under_the_directory_before_deleting_it()
    {
        string root = Path.Combine(Path.GetTempPath(), $"GitExtensions.Avalonia.TestDirectoryTests-{Guid.NewGuid():N}");
        string repository = Path.Combine(root, "repository");
        string neighbor = Path.Combine(root, "neighbor");
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        Directory.CreateDirectory(neighbor);
        try
        {
            int orphansBefore = CountOrphanedInotifyInstances();
            GitExtSettingsCache distributed = GitExtSettingsCache.Create(Path.Combine(repository, "GitExtensions.settings"));
            GitExtSettingsCache local = GitExtSettingsCache.Create(Path.Combine(repository, ".git", "GitExtensions.settings"));
            GitExtSettingsCache outside = GitExtSettingsCache.Create(Path.Combine(neighbor, "GitExtensions.settings"));
            distributed.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents.Should().BeTrue();
            local.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents.Should().BeTrue();

            TestDirectory.Delete(repository);

            Directory.Exists(repository).Should().BeFalse();
            distributed.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents.Should().BeFalse();
            local.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents.Should().BeFalse();
            outside.GetTestAccessor().FileSystemWatcher.EnableRaisingEvents.Should().BeTrue("only caches under the deleted directory are disposed");
            CountOrphanedInotifyInstances().Should().Be(orphansBefore, "a watcher stopped before its directory is deleted releases its inotify instance");
            GC.KeepAlive(outside);
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    /// <summary>
    ///  Counts this process's inotify instances that no longer watch anything, as left by a watcher whose directory was deleted first.
    /// </summary>
    private static int CountOrphanedInotifyInstances()
    {
        if (!OperatingSystem.IsLinux())
        {
            return 0;
        }

        int count = 0;
        foreach (string descriptor in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
        {
            try
            {
                if (new FileInfo(descriptor).LinkTarget == "anon_inode:inotify"
                    && !File.ReadLines(Path.Combine("/proc/self/fdinfo", Path.GetFileName(descriptor))).Any(line => line.StartsWith("inotify wd:", StringComparison.Ordinal)))
                {
                    count++;
                }
            }
            catch (IOException)
            {
                // The descriptor was closed while enumerating.
            }
        }

        return count;
    }
}
