using GitCommands;
using Microsoft.Win32;
using NUnit.Framework;
using NUnit.Framework.Interfaces;

namespace CommonTestUtils;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TestAppSettingsAttribute : Attribute, ITestAction
{
    private static readonly Lazy<DirectoryInfo> _directory = new(() => Directory.CreateTempSubdirectory("GitExtensions.Tests-"));
    private static readonly Lazy<RegistryKey> _registryKey = new(() => Registry.CurrentUser.CreateSubKey(RegistryPath, writable: true, RegistryOptions.Volatile));
    private static string RegistryPath => $@"Software\{_directory.Value.Name}";

    static TestAppSettingsAttribute()
    {
        // Some forms create temp files by display name. Keep those and any child git processes inside this run.
        string temp = Directory.CreateDirectory(Path.Combine(DataDirectory, "tmp")).FullName;
        Environment.SetEnvironmentVariable("TEMP", temp);
        Environment.SetEnvironmentVariable("TMP", temp);

        AppSettings.TestAccessor.ConfigureStorage(new(() => DataDirectory), _registryKey);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanUpProfile();
    }

    /// <summary>
    ///  Gets the private data directory for this test host.
    /// </summary>
    public static string DataDirectory => _directory.Value.FullName;

    private static void CleanUpProfile()
    {
        try
        {
            if (_registryKey.IsValueCreated)
            {
                _registryKey.Value.Dispose();
                Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
            }

            if (_directory.IsValueCreated)
            {
                // Git object files can be read-only, especially on CI where per-repository cleanup is skipped.
                EnumerationOptions options = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (FileInfo file in _directory.Value.EnumerateFiles("*", options))
                {
                    if (file.IsReadOnly)
                    {
                        file.IsReadOnly = false;
                    }
                }

                _directory.Value.Delete(recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not clean up test profile '{DataDirectory}': {ex.Message}");
        }
    }

    public ActionTargets Targets => ActionTargets.Suite;

    public void BeforeTest(ITest test)
    {
        string settingsPath = Path.Combine(DataDirectory, AppSettings.SettingsFileName);
        AppSettings.LocalApplicationDataPath.Value.Should().Be(DataDirectory);
        AppSettings.SettingsContainer.SettingsCache.SettingsFilePath.Should().Be(settingsPath);
        File.Delete(settingsPath);
        AppSettings.SettingsContainer.SettingsCache.Load();

        AppSettings.CheckForUpdates.Value = false;
        AppSettings.ShowAvailableDiffTools.Value = false;

        // Create the settings file so that the SettingsCache does not think it should reload the file again and again
        AppSettings.SettingsContainer.SettingsCache.Save();
    }

    public void AfterTest(ITest test)
    {
        AppSettings.SettingsContainer.SettingsCache.Dispose();
    }
}
