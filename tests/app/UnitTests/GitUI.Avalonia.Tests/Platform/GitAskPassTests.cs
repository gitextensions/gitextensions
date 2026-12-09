using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Headless.NUnit;
using CommonTestUtils;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Platform;
using GitExtensions.Platform.Git;
using GitExtensions.Platform.Host;
using GitExtensions.Platform.Terminal;
using GitExtUtils;
using GitUI.Compat;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class GitAskPassTests
{
    private const string Marker = "GITEXTENSIONS_ASKPASS";
    private const string SshAskPass = "SSH_ASKPASS";
    private const string OriginalSshAskPass = "GITEXTENSIONS_ORIGINAL_SSH_ASKPASS";
    private const string GitAskPassVariable = "GIT_ASKPASS";
    private static string AskPassExecutable => OperatingSystem.IsWindows() ? "GitExtensions.Avalonia.AskPass.exe" : "GitExtensions.Avalonia.AskPass";
    private Dictionary<string, string?> _environment = null!;

    [SetUp]
    public void SetUp()
    {
        string[] names = [Marker, SshAskPass, OriginalSshAskPass, GitAskPassVariable, "SSH_ASKPASS_REQUIRE", "PATH", "HOME", "TERM", "DISPLAY"];
        _environment = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        Environment.SetEnvironmentVariable(Marker, null);
        Environment.SetEnvironmentVariable(SshAskPass, null);
        Environment.SetEnvironmentVariable(OriginalSshAskPass, null);
    }

    [TearDown]
    public void TearDown()
    {
        foreach ((string name, string? value) in _environment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    [TestCase(null, null)]
    [TestCase(null, "fixture-git-askpass")]
    [TestCase("fixture-ssh-askpass", null)]
    [TestCase("ssh-askpass", "fixture-git-askpass")]
    public void Initialize_should_preserve_user_programs_and_restore_the_terminal_environment(
        string? inheritedSsh, string? inheritedGit)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);
        Environment.SetEnvironmentVariable(SshAskPass, inheritedSsh);
        Environment.SetEnvironmentVariable(GitAskPassVariable, inheritedGit);

        string application = Path.GetFullPath(Path.Combine("mounted", AskPassExecutable));
        using IDisposable capture = GitAskPass.TestAccessor.Initialize(application);

        bool useFallback = inheritedSsh is null || (!OperatingSystem.IsWindows() && inheritedSsh == "ssh-askpass");
        Environment.GetEnvironmentVariable(SshAskPass).Should().Be(useFallback ? application : inheritedSsh);
        Environment.GetEnvironmentVariable(GitAskPassVariable).Should().Be(inheritedGit);
        Environment.GetEnvironmentVariable(Marker).Should().Be("1");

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
        terminal.Should().NotContainKey(OriginalSshAskPass);
    }

    [Test]
    public void Initialize_should_leave_Flatpak_to_the_packaged_prompt()
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: true);
        using IDisposable capture = GitAskPass.TestAccessor.Initialize("/app/bin/GitExtensions.Avalonia");

        Environment.GetEnvironmentVariable(SshAskPass).Should().BeNull();
        Environment.GetEnvironmentVariable(Marker).Should().BeNull();
    }

    [TestCase("Password for 'https://example.test': ")]
    [TestCase("Enter passphrase for key '/home/test/.ssh/id_ed25519': ")]
    [TestCase("Are you sure you want to continue connecting (yes/no/[fingerprint])? ")]
    public void GetPrompt_should_require_the_askpass_apphost_and_exactly_one_marked_argument(string prompt)
    {
        GitAskPass.TestAccessor.GetPrompt(AskPassExecutable, prompt).Should().BeNull();

        Environment.SetEnvironmentVariable(Marker, "1");
        GitAskPass.TestAccessor.GetPrompt(AskPassExecutable).Should().BeNull();
        GitAskPass.TestAccessor.GetPrompt(AskPassExecutable, "openrepo", prompt).Should().BeNull();
        GitAskPass.TestAccessor.GetPrompt(AskPassExecutable, prompt).Should().Be(prompt);
        GitAskPass.TestAccessor.GetPrompt("GitExtensions.Avalonia", prompt).Should().BeNull();
    }

    [Test]
    public void Initialize_should_use_the_built_askpass_apphost()
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);
        using IDisposable capture = GitAskPass.TestAccessor.Capture();
        GitAskPass.Initialize();

        string? askPass = Environment.GetEnvironmentVariable(SshAskPass);
        askPass.Should().Be(Path.Combine(AppContext.BaseDirectory, AskPassExecutable));
        File.Exists(askPass).Should().BeTrue();
    }

    [TestCase("browse")]
    [TestCase("a repository")]
    public void Restart_should_keep_single_arguments_and_clean_the_child_environment(string argument)
    {
        string executable = Path.GetFullPath("GitExtensions.Avalonia");
        using IDisposable capture = GitAskPass.TestAccessor.Initialize(AskPassExecutable);

        ProcessStartInfo restart = ApplicationProcess.CreateRestartStartInfo(executable, ["GitExtensions.Avalonia.dll", argument]);

        restart.ArgumentList.Should().Equal(argument);
        restart.WorkingDirectory.Should().Be(Environment.CurrentDirectory);
        restart.Environment.Should().NotContainKeys(Marker, SshAskPass, OriginalSshAskPass);
        GitAskPass.TestAccessor.GetPrompt(restart.FileName, restart.ArgumentList.ToArray()).Should().BeNull();
    }

    [Test]
    public void Bug_reporter_should_inherit_the_user_askpass_without_the_application_marker()
    {
        const string original = "fixture-ssh-askpass";
        Environment.SetEnvironmentVariable(SshAskPass, original);
        using IDisposable capture = GitAskPass.TestAccessor.Initialize(AskPassExecutable);
        Environment.SetEnvironmentVariable(SshAskPass, "effective-child-askpass");
        Action<ProcessStartInfo>? previous = AvaloniaBugReportProcess.TestAccessor.StartProcess;
        ProcessStartInfo? launched = null;
        try
        {
            AvaloniaBugReportProcess.TestAccessor.StartProcess = start => launched = start;
            AvaloniaBugReportProcess.Start("report");
        }
        finally
        {
            AvaloniaBugReportProcess.TestAccessor.StartProcess = previous;
        }

        ProcessStartInfo reporter = launched.Should().BeOfType<ProcessStartInfo>().Subject;
        reporter.ArgumentList.TakeLast(2).Should().Equal("--bugreport", "report");
        reporter.Environment[SshAskPass].Should().Be(original);
        reporter.Environment.Should().NotContainKeys(Marker, OriginalSshAskPass);
    }

    [TestCase(null)]
    [TestCase("fixture-ssh-askpass")]
    [TestCase("ssh-askpass")]
    public void Terminal_should_restore_the_original_askpass_in_a_relaunched_instance(string? original)
    {
        Environment.SetEnvironmentVariable(SshAskPass, original);
        using IDisposable parent = GitAskPass.TestAccessor.Initialize(AskPassExecutable);
        // A shared Windows launcher can change SSH_ASKPASS before launching the next instance.
        Environment.SetEnvironmentVariable(SshAskPass, "effective-child-askpass");
        using IDisposable child = GitAskPass.TestAccessor.Initialize(AskPassExecutable);

        ProcessStartInfo? launched = null;
        TerminalLauncher launcher = new(_ => null, executable => executable, start => launched = start,
            OperatingSystem.IsWindows() ? TerminalPlatform.Windows : TerminalPlatform.Linux);
        launcher.Launch(Path.GetTempPath());

        IDictionary<string, string?> terminal = launched.Should().BeOfType<ProcessStartInfo>().Subject.Environment;
        terminal.TryGetValue(SshAskPass, out string? restored);
        restored.Should().Be(original);
        terminal.Should().NotContainKeys(Marker, OriginalSshAskPass);
    }

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void Initialize_should_allow_the_shared_Git_launcher_to_use_an_installed_helper(bool helperExists)
    {
        using IDisposable platform = AppPlatform.GetTestAccessor().Replace(isFlatpak: false);
        string directory = Directory.CreateTempSubdirectory("GitExtensions.AskPass-").FullName;
        try
        {
            string legacyHelper = Path.Combine(directory, "GitExtSshAskPass.exe");
            if (helperExists)
            {
                File.WriteAllText(legacyHelper, string.Empty);
            }

            using IDisposable installation = RegistryTestIsolation.UseInstallDirectory(directory);
            AppSettings.GetInstallDir().Should().Be(directory);
            string application = Path.Combine(directory, AskPassExecutable);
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
            TestDirectory.Delete(directory);
        }
    }
}
