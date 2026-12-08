using GitExtensions.Platform;
using GitExtensions.Platform.Git;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class GitProcessEnvironmentTests
{
    [Test]
    public void BuildCredentialOverrides_should_preserve_the_existing_entries_and_quote_the_AppImage()
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);

        IReadOnlyDictionary<string, string> overrides = GitProcessEnvironment.BuildCredentialOverrides(
            useBuiltInStorage: true, "2", "/app/mounted/GitExtensions.Avalonia", null, "/home/user/GE's build.AppImage");

        if (!OperatingSystem.IsLinux())
        {
            overrides.Should().BeEmpty();
            return;
        }

        overrides.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["GITEXTENSIONS_CREDENTIAL_CONFIG_START"] = "2",
            ["GIT_CONFIG_COUNT"] = "4",
            ["GIT_CONFIG_KEY_2"] = "credential.helper",
            ["GIT_CONFIG_VALUE_2"] = string.Empty,
            ["GIT_CONFIG_KEY_3"] = "credential.helper",
            ["GIT_CONFIG_VALUE_3"] = "!'/home/user/GE'\"'\"'s build.AppImage' --git-credential",
        });
    }

    [TestCase(false, false, null)]
    [TestCase(true, true, "2")]
    [TestCase(false, true, "bad")]
    [TestCase(false, true, "2147483647")]
    public void BuildCredentialOverrides_should_keep_the_existing_Git_environment(bool flatpak, bool selected, string? count)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(flatpak);

        GitProcessEnvironment.BuildCredentialOverrides(selected, count, "/app/ged", null, null).Should().BeEmpty();
    }
}
