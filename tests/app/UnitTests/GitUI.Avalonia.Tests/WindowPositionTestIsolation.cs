using System.Reflection;
using System.Security.Cryptography;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Settings;
using GitExtensionsTests;
using GitUI;
using GitUIPluginInterfaces;

[SetUpFixture]
public sealed class WindowPositionTestIsolation
{
    private readonly Dictionary<string, string?> _originalTempPaths = new(StringComparer.Ordinal);
    private Func<string> _originalConfigFilePathProvider = null!;
    private string _originalWorkingDirectory = null!;
    private DirectoryInfo? _testTemp;
    private string _settingsDirectory = null!;
    private Lazy<string?>? _originalApplicationDataPath;
    private DistributedSettings? _originalSettingsContainer;
    private GitExtSettingsCache? _isolatedSettingsCache;
    private string _originalSettingsPath = null!;
    private string? _originalSettingsHash;
    private Microsoft.VisualStudio.Threading.JoinableTaskContext? _compositionContext;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _originalWorkingDirectory = Environment.CurrentDirectory;
        _testTemp = Directory.CreateTempSubdirectory("gt-");
        _settingsDirectory = Path.Combine(_testTemp.FullName, "settings");
        _originalConfigFilePathProvider = WindowPositionList.ConfigFilePathProvider;
        try
        {
            // The Avalonia NUnit adapter may bypass per-test teardown when a test throws.
            string[] variables = OperatingSystem.IsWindows() ? ["TEMP", "TMP"] : ["TMPDIR"];
            foreach (string variable in variables)
            {
                _originalTempPaths.Add(variable, Environment.GetEnvironmentVariable(variable));
                Environment.SetEnvironmentVariable(variable, _testTemp.FullName);
            }

            Directory.CreateDirectory(_settingsDirectory);
            GitTestIsolation.Install(_settingsDirectory);

            // The existing accessor first initializes AppSettings, which may read the test
            // host's normal profile. Never delete, reset, or save that profile for a test run.
            AppSettings.TestAccessor accessor = AppSettings.GetTestAccessor();
            if (OperatingSystem.IsWindows())
            {
                RegistryTestIsolation.SettingsKeyName.Should().Contain(RegistryTestIsolation.TestRoot);
                TestContext.Progress.WriteLine($"Isolated registry: {RegistryTestIsolation.SettingsKeyName}");
            }

            _originalApplicationDataPath = accessor.ApplicationDataPath;
            _originalSettingsContainer = AppSettings.SettingsContainer;
            _originalSettingsPath = _originalSettingsContainer.SettingsCache.SettingsFilePath;
            _originalSettingsHash = SettingsHash(_originalSettingsPath);

            string settingsPath = Path.Combine(_settingsDirectory, AppSettings.SettingsFileName);
            _isolatedSettingsCache = GitExtSettingsCache.Create(settingsPath, useSharedCache: false);
            DistributedSettings settings = new(lowerPriority: null, _isolatedSettingsCache, SettingLevel.Unknown);
            accessor.ApplicationDataPath = new Lazy<string?>(() => _settingsDirectory);
            SetSettingsContainer(settings);
            AppSettings.TelemetryEnabled.Value = false;
            AppSettings.CheckForUpdates.Value = false;
            WindowPositionList.ConfigFilePathProvider = () => Path.Combine(_settingsDirectory, "WindowPositions.xml");

            AppSettings.SettingsFilePath.Should().Be(settingsPath);
            AppSettings.SettingsContainer.SettingsCache.Should().BeSameAs(_isolatedSettingsCache);
            Path.GetDirectoryName(WindowPositionList.ConfigFilePathProvider()).Should().Be(_settingsDirectory);
            AppSettings.GetString("Detailed.ShowSplitViewLayout", null).Should().BeNull(
                "the assembly must start with its own fresh profile, not inherit a previous interactive or test session");
            AppSettings.ShowSplitViewLayout.Value.Should().BeTrue();
            AppSettings.SshPath.Should().BeEmpty("the test assembly starts with its own unconfigured SSH profile");
            // Compose all test plugins before any consumer materializes the cached provider.
            if (!PreviewabilityTests.IsDesignAuditChild)
            {
                _compositionContext = new Microsoft.VisualStudio.Threading.JoinableTaskContext();
                ThreadHelper.JoinableTaskContext = _compositionContext;
                ManagedExtensibility.Initialise(
                [
                    typeof(AppVeyorIntegration.AppVeyorIntegrationMetadata).Assembly,
                    typeof(AzureDevOpsIntegration.AzureDevOpsIntegrationMetadata).Assembly,
                    typeof(GitExtensions.Plugins.GitHubActionsIntegration.GitHubActionsIntegrationMetadataAttribute).Assembly,
                    typeof(GitExtensions.Plugins.GitlabIntegration.GitlabIntegrationMetadataAttribute).Assembly,
                    typeof(JenkinsIntegration.JenkinsIntegrationMetadata).Assembly,
                    typeof(TeamCityIntegration.TeamCityIntegrationMetadataAttribute).Assembly,
                ]);
            }

            TestContext.Progress.WriteLine($"Isolated settings: {settingsPath}");
            TestContext.Progress.WriteLine($"Preserved profile: {_originalSettingsPath}; SHA256={_originalSettingsHash ?? "<absent>"}");
        }
        catch
        {
            RestoreSettings();
            throw;
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        try
        {
            SettingsHash(_originalSettingsPath).Should().Be(_originalSettingsHash,
                "tests must not change the original test host profile while using the isolated cache");
            TestContext.Progress.WriteLine($"Preserved profile unchanged: {_originalSettingsPath}; SHA256={_originalSettingsHash ?? "<absent>"}");
        }
        finally
        {
            RestoreSettings();
        }
    }

    private void RestoreSettings()
    {
        try
        {
            if (_originalSettingsContainer is not null)
            {
                SetSettingsContainer(_originalSettingsContainer);
            }

            if (_originalApplicationDataPath is not null)
            {
                AppSettings.GetTestAccessor().ApplicationDataPath = _originalApplicationDataPath;
            }

            WindowPositionList.ConfigFilePathProvider = _originalConfigFilePathProvider;
        }
        finally
        {
            try
            {
                RegistryTestIsolation.VerifyAndDispose();
                _isolatedSettingsCache?.Dispose();
                _compositionContext?.Dispose();
            }
            finally
            {
                // Some Git commands leave the process in their repository when the test finishes.
                Environment.CurrentDirectory = _originalWorkingDirectory;
                foreach ((string variable, string? value) in _originalTempPaths)
                {
                    Environment.SetEnvironmentVariable(variable, value);
                }

                _originalTempPaths.Clear();
                if (_testTemp is { } testTemp)
                {
                    _testTemp = null;
                    TestDirectory.Delete(testTemp.FullName);
                }
            }
        }
    }

    private static void SetSettingsContainer(DistributedSettings settings)
    {
        // Assembly-lifetime isolation cannot use the synchronous UsingContainer action:
        // that would hold the original cache lock across asynchronous UI tests. Keep the
        // private-setter reflection here in test infrastructure, not in shipping code.
        MethodInfo setter = typeof(AppSettings).GetProperty(
                nameof(AppSettings.SettingsContainer), BindingFlags.Public | BindingFlags.Static)!
            .GetSetMethod(nonPublic: true)!;
        setter.Invoke(obj: null, [settings]);
    }

    private static string? SettingsHash(string path) =>
        File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : null;
}
