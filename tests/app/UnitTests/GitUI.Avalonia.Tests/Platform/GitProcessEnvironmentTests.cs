using Avalonia.Headless.NUnit;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform;
using GitExtensions.Platform.Git;
using GitExtUtils;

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

    [AvaloniaTest]
    public void Execute_should_suppress_authentication_prompts_only_in_the_background_child()
    {
        string? parentAskPass = Environment.GetEnvironmentVariable("GIT_ASKPASS");
        string? parentUnlock = Environment.GetEnvironmentVariable(GitProcessEnvironment.MayUnlockKeyring);
        GitArgumentBuilder command = new("ge-test-auth-environment")
        {
            new GitConfigItem("alias.ge-test-auth-environment", """
                !case ${GIT_ASKPASS-unset}:$GIT_TERMINAL_PROMPT:$SSH_ASKPASS_REQUIRE:$GITEXTENSIONS_KEYRING_MAY_UNLOCK in
                :0:never:0) exit 0;; *) exit 42;; esac
                """.ReplaceLineEndings(" ")),
        };

        ExecutionResult result = BackgroundGit.Execute(new Executable(AppSettings.GitCommand), command);

        result.ExitedSuccessfully.Should().BeTrue(result.AllOutput);
        Environment.GetEnvironmentVariable("GIT_ASKPASS").Should().Be(parentAskPass);
        Environment.GetEnvironmentVariable(GitProcessEnvironment.MayUnlockKeyring).Should().Be(parentUnlock);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Platform("Linux")]
    public void ApplyCredentialSettings_should_allow_credentials_from_ordinary_Git_callers(bool flatpak)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(flatpak);
        const string variable = GitProcessEnvironment.MayUnlockKeyring;
        string? previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, null);
        try
        {
            GitProcessEnvironment.TestAccessor.ApplyCredentialSettings(useBuiltInStorage: true);
            Environment.GetEnvironmentVariable(variable).Should().BeNull();
        }
        finally
        {
            GitProcessEnvironment.TestAccessor.ApplyCredentialSettings(useBuiltInStorage: false);
            Environment.SetEnvironmentVariable(variable, previous);
        }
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
