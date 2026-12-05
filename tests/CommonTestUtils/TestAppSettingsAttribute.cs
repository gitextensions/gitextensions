using System.Security.Cryptography;
using System.Text;
using GitCommands;
using NUnit.Framework;
using NUnit.Framework.Interfaces;

namespace CommonTestUtils;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TestAppSettingsAttribute : Attribute, ITestAction
{
    private readonly Semaphore _semaphore = new(initialCount: 1, maximumCount: 1, GetSemaphoreName());

    public ActionTargets Targets => ActionTargets.Suite;

    public void BeforeTest(ITest test)
    {
        _semaphore.WaitOne();

        // Never delete a profile's settings if a runner starts without the test runtime configuration.
        string settingsPath = Path.Combine(AppContext.BaseDirectory, "TestAppData", AppSettings.SettingsFileName);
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

        _semaphore.Release();
    }

    private static string GetSemaphoreName()
    {
        // Only hosts sharing an output directory can reset each other's settings. Hash the path
        // because Windows semaphore names cannot contain backslashes and are length-limited.
        byte[] path = Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToUpperInvariant());
        return "GitExtensionsTestSettings-" + Convert.ToHexString(SHA256.HashData(path));
    }
}
