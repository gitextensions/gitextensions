using Avalonia.Headless.NUnit;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform;
using GitExtensions.Platform.Git;
using GitExtUtils;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class GitAskPassTests
{
    private const string Marker = "GITEXTENSIONS_ASKPASS";
    private const string SshAskPass = "SSH_ASKPASS";
    private const string GitAskPassVariable = "GIT_ASKPASS";
    private Dictionary<string, string?> _environment = null!;

    [SetUp]
    public void SetUp()
    {
        string[] names = [Marker, SshAskPass, GitAskPassVariable, "SSH_ASKPASS_REQUIRE", "PATH", "HOME", "TERM", "DISPLAY"];
        _environment = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        Environment.SetEnvironmentVariable(Marker, null);
        Environment.SetEnvironmentVariable(SshAskPass, null);
    }

    [TearDown]
    public void TearDown()
    {
        foreach ((string name, string? value) in _environment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [TestCase(null, null, false)]
    [TestCase(null, "fixture-git-askpass", false)]
    [TestCase("fixture-ssh-askpass", null, false)]
    [TestCase("ssh-askpass", "fixture-git-askpass", false)]
    [TestCase(null, null, true)]
    public void Initialize_should_preserve_user_programs_and_restore_the_terminal_environment(
        string? inheritedSsh, string? inheritedGit, bool useAppImage)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);
        Environment.SetEnvironmentVariable(SshAskPass, inheritedSsh);
        Environment.SetEnvironmentVariable(GitAskPassVariable, inheritedGit);

        string application = Path.GetFullPath("mounted/GitExtensions.Avalonia");
        string? appImage = useAppImage ? Path.GetFullPath("Git Extensions.AppImage") : null;
        using IDisposable capture = GitAskPass.TestAccessor.Initialize(application, appImage: appImage);

        bool useFallback = inheritedSsh is null || (!OperatingSystem.IsWindows() && inheritedSsh == "ssh-askpass");
        Environment.GetEnvironmentVariable(SshAskPass).Should().Be(useFallback ? appImage ?? application : inheritedSsh);
        Environment.GetEnvironmentVariable(GitAskPassVariable).Should().Be(inheritedGit);
        Environment.GetEnvironmentVariable(Marker).Should().Be(useFallback ? "1" : null);

        Dictionary<string, string?> terminal = new()
        {
            [SshAskPass] = "effective-child-askpass",
            [GitAskPassVariable] = inheritedGit,
            [Marker] = "1",
        };
        GitProcessEnvironment.RestoreTerminalEnvironment(terminal);
        terminal.GetValueOrDefault(SshAskPass).Should().Be(inheritedSsh);
        terminal.GetValueOrDefault(GitAskPassVariable).Should().Be(inheritedGit);
        terminal.Should().NotContainKey(Marker);
    }

    [Test]
    public void Initialize_should_leave_Flatpak_to_the_packaged_prompt()
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: true);
        using IDisposable capture = GitAskPass.TestAccessor.Initialize("/app/bin/GitExtensions.Avalonia");

        Environment.GetEnvironmentVariable(SshAskPass).Should().BeNull();
        Environment.GetEnvironmentVariable(Marker).Should().BeNull();
    }

    [Test]
    public void GetPrompt_should_require_the_marker_and_exactly_one_argument()
    {
        const string prompt = "Password for 'https://example.test': ";
        GitAskPass.GetPrompt([prompt]).Should().BeNull();

        Environment.SetEnvironmentVariable(Marker, "1");
        GitAskPass.GetPrompt([]).Should().BeNull();
        GitAskPass.GetPrompt(["openrepo", prompt]).Should().BeNull();
        GitAskPass.GetPrompt([prompt]).Should().Be(prompt);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [Platform("Win")]
    public void Initialize_should_allow_the_shared_Git_launcher_to_use_an_installed_helper(bool helperExists)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);
        string directory = Directory.CreateTempSubdirectory("GitExtensions.AskPass-").FullName;
        string? previousInstallDir = AppSettings.GetInstallDir();
        try
        {
            string legacyHelper = Path.Combine(directory, "GitExtSshAskPass.exe");
            if (helperExists)
            {
                File.WriteAllText(legacyHelper, string.Empty);
            }

            AppSettings.SetInstallDir(directory);
            AppSettings.GetInstallDir().Should().Be(directory);
            string application = Path.Combine(directory, "GitExtensions.Avalonia.exe");
            using IDisposable capture = GitAskPass.TestAccessor.Initialize(application);
            GitArgumentBuilder readAskPass = new("ge-test-read-askpass")
            {
                new GitConfigItem("alias.ge-test-read-askpass", "!printf '%s\\n' \"$SSH_ASKPASS\""),
            };

            string output = new Executable(AppSettings.GitCommand, directory).GetOutput(readAskPass);

            output.Trim().Should().Be(helperExists ? legacyHelper : application);
        }
        finally
        {
            AppSettings.SetInstallDir(previousInstallDir ?? string.Empty);
            TestDirectory.Delete(directory);
        }
    }
}
