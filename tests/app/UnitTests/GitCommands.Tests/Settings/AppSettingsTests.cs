using System.CodeDom.Compiler;
using System.Reflection;
using System.Text;
using CommonTestUtils;
using GitCommands;
using GitCommands.Settings;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitUIPluginInterfaces;
using Microsoft;

namespace GitCommandsTests.Settings;
internal sealed class AppSettingsTests
{
    private const string SettingsFileContent = @"<?xml version=""1.0"" encoding=""utf-8""?><dictionary />";

    [TestCase(null, "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("\t", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("33.33", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("33.33.33", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("33.33.33.33", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("a", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("5", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("v4.5", "https://git-extensions-documentation.readthedocs.org/en/main/")]
    [TestCase("4.5", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("4.5.", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("4.5.0", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("4.5.2", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("4.5.2.1", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("4.5.2x", "https://git-extensions-documentation.readthedocs.org/en/release-4.5/")]
    [TestCase("40.501.123", "https://git-extensions-documentation.readthedocs.org/en/release-40.501/")]
    public void SetDocumentationBaseUrl_should_currectly_append_version(string? version, string expected)
    {
        AppSettings.GetTestAccessor().ResetDocumentationBaseUrl();

        AppSettings.SetDocumentationBaseUrl(version!);
        AppSettings.DocumentationBaseUrl.Should().Be(expected);
    }

    [Test]
    [TestCase(-5, 0)]
    [TestCase(0, 0)]
    [TestCase(5, 5)]
    [TestCase(100, 100)]
    [TestCase(101, 100)]
    [TestCase(10000, 100)]
    public void MaxDiffFileSizeMb_should_clamp_value_to_valid_range(int input, int expected)
    {
        using TempFileCollection tempFiles = new();
        string filePath = tempFiles.AddExtension(".settings");
        tempFiles.AddFile(filePath + ".backup", keepFile: false);
        File.WriteAllText(filePath, SettingsFileContent);
        using GitExtSettingsCache cache = GitExtSettingsCache.Create(filePath);
        DistributedSettings container = new(lowerPriority: null, cache, SettingLevel.Unknown);

        AppSettings.UsingContainer(container, () =>
        {
            AppSettings.MaxDiffFileSizeMb.Value = input;
            AppSettings.MaxDiffFileSizeMb.Value.Should().Be(expected);
        });
    }

    [Test]
    [TestCase("-5", 0)]
    [TestCase("5000", 100)]
    public void MaxDiffFileSizeMb_should_clamp_invalid_persisted_value(string storedValue, int expected)
    {
        using TempFileCollection tempFiles = new();
        string filePath = tempFiles.AddExtension(".settings");
        tempFiles.AddFile(filePath + ".backup", keepFile: false);
        // The settings file stores values wrapped in a <string> element, matching
        // the format produced by GitExtSettingsCache.WriteSettings.
        File.WriteAllText(filePath, $@"<?xml version=""1.0"" encoding=""utf-8""?><dictionary><item><key><string>maxdifffilesize</string></key><value><string>{storedValue}</string></value></item></dictionary>");
        using GitExtSettingsCache cache = GitExtSettingsCache.Create(filePath);
        DistributedSettings container = new(lowerPriority: null, cache, SettingLevel.Unknown);

        AppSettings.UsingContainer(container, () =>
        {
            AppSettings.MaxDiffFileSizeMb.Value.Should().Be(expected);
        });
    }

    /// <summary>
    ///  Verifies that ISetting property names (storage keys) remain stable across changes.
    /// </summary>
    [Test]
    public Task ISetting_properties_should_have_stable_storage_keys_and_type()
    {
        StringBuilder sb = new();
        IOrderedEnumerable<PropertyInfo> properties = typeof(AppSettings)
            .GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => IsISettingType(p.PropertyType))
            .OrderBy(p => p.Name, StringComparer.Ordinal);
        foreach (PropertyInfo property in properties)
        {
            object setting = property.GetValue(null)!;
            string fullPath = (string)setting.GetType()
                .GetProperty(nameof(ISetting<int>.FullPath))!
                .GetValue(setting)!;
            Type type = property.PropertyType;
            sb.Append(type.Name);
            if (type.IsGenericType)
            {
                sb.Append('<').Append(type.GenericTypeArguments[0].Name).Append('>');
            }

            sb.AppendLine($" {property.Name} = {fullPath}");
        }

        return Verifier.Verify(sb.ToString());

        static bool IsISettingType(Type type)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ISetting<>))
            {
                return true;
            }

            return type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ISetting<>));
        }
    }

    [TestCaseSource(nameof(TemporaryDirectoriesDuringDiscovery))]
    public void TestAppSettingsAttribute_should_isolate_temporary_storage_before_discovery(string tempPath, string? temp, string? tmp)
    {
        string expected = Path.Combine(TestAppSettingsAttribute.DataDirectory, "tmp");
        Path.TrimEndingDirectorySeparator(tempPath).Should().Be(expected);
        temp.Should().Be(expected);
        tmp.Should().Be(expected);
    }

    private static IEnumerable<TestCaseData> TemporaryDirectoriesDuringDiscovery()
    {
#pragma warning disable S5443 // Read the isolated paths for assertions; no files are created here.
        yield return new TestCaseData(
            Path.GetTempPath(),
            Environment.GetEnvironmentVariable("TEMP"),
            Environment.GetEnvironmentVariable("TMP"))
            .SetName(nameof(TestAppSettingsAttribute_should_isolate_temporary_storage_before_discovery));
#pragma warning restore S5443
    }
}
