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
    public void Execute_should_suppress_authentication_prompts_only_in_the_linux_background_child()
    {
        Dictionary<string, string> inherited = new()
        {
            ["GIT_ASKPASS"] = "fixture-askpass",
            ["GIT_TERMINAL_PROMPT"] = "1",
            ["GCM_INTERACTIVE"] = "auto",
            ["SSH_ASKPASS_REQUIRE"] = "prefer",
            [GitProcessEnvironment.MayUnlockKeyring] = "1",
        };
        var previous = inherited.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        const string readEnvironment = "!printf '%s\\n' \"$GIT_ASKPASS:$GIT_TERMINAL_PROMPT:$GCM_INTERACTIVE:$SSH_ASKPASS_REQUIRE:$GITEXTENSIONS_KEYRING_MAY_UNLOCK\"";
        GitArgumentBuilder command = new("ge-test-auth-environment")
        {
            new GitConfigItem("alias.ge-test-auth-environment", readEnvironment),
        };

        try
        {
            foreach ((string name, string value) in inherited)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            Executable git = new(AppSettings.GitCommand);
            ExecutionResult ordinary = git.Execute(command);
            ExecutionResult scheduled = BackgroundGit.Execute(git, command);

            ordinary.StandardOutput.Trim().Should().StartWith("fixture-askpass:1:auto:").And.EndWith(":1");
            scheduled.StandardOutput.Trim().Should().Be(OperatingSystem.IsLinux() ? ":0:never:never:0" : ordinary.StandardOutput.Trim());
            foreach (string name in inherited.Keys)
            {
                if (name != "SSH_ASKPASS_REQUIRE")
                {
                    Environment.GetEnvironmentVariable(name).Should().Be(inherited[name]);
                }
            }
        }
        finally
        {
            foreach ((string name, string? value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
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
