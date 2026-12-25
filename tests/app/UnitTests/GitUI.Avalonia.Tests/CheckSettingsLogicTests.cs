using System.Diagnostics;
using GitCommands;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;
using GitExtUtils;
using GitUI;
using GitUI.CommandsDialogs.SettingsDialog;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class CheckSettingsLogicTests
{
    private string _directory = null!;
    private string _gitCommand = null!;
    private string? _gitRoot;
    private string? _junction;

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
        _directory = Path.Combine(Path.GetTempPath(), $"GitExtensions.GitDiscovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
        _gitCommand = AppSettings.GitCommandValue;
        _gitRoot = Environment.GetEnvironmentVariable("GITEXT_GIT");
        _junction = null;
    }

    [TearDown]
    public void TearDown()
    {
        AppSettings.GitCommandValue = _gitCommand;
        Environment.SetEnvironmentVariable("GITEXT_GIT", _gitRoot);
        if (_junction is not null && Directory.Exists(_junction))
        {
            Directory.Delete(_junction);
        }

        TestDirectory.Delete(_directory);
    }

    [Test]
    public void GetAvailable_should_discover_helpers_in_the_configured_Windows_Git_installation()
    {
        string gitDirectory = Path.Combine(_directory, "bin");
        Directory.CreateDirectory(gitDirectory);
        string git = Path.Combine(gitDirectory, "git.exe");
        File.WriteAllText(git, string.Empty);
        File.WriteAllText(Path.Combine(gitDirectory, "git-credential-fixture.exe"), string.Empty);
        AppSettings.GitCommandValue = git;

        IReadOnlyList<string> helpers = GitCredentialHelpers.GetAvailable(workingDirectory: null);

        helpers.Contains("fixture").Should().Be(OperatingSystem.IsWindows());
        helpers.Should().Contain(["oauth", "store", "cache"]);
    }

    [Test]
    public void GetWindowsInstallDirectory_should_read_the_shared_installation_on_Windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            GitInstallation.GetWindowsInstallDirectory().Should().BeNull();
            return;
        }

        using IDisposable installation = RegistryTestIsolation.UseInstallDirectory(_directory);
        GitInstallation.GetWindowsInstallDirectory().Should().Be(_directory);
    }

    [Test]
    [Platform("Linux")]
    public void SolveGitExtensionsDir_should_leave_the_install_setting_alone_outside_Windows()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.SetInstallDir(_directory);
        CheckSettingsLogic.SolveGitExtensionsDir().Should().BeTrue();
        AppSettings.GetInstallDir().Should().Be(_directory);
    }

    [Test]
    [TestCase(true, true, false)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    [TestCase(false, false, false)]
    [TestCase(true, true, true)]
    [TestCase(true, false, true)]
    public void SolveGitExtensionsDir_should_preserve_a_registered_WinForms_installation(bool applicationExists, bool winFormsExists, bool portableWindows)
    {
        string application = Path.Combine(_directory, "Avalonia");
        string registered = Path.Combine(_directory, "registered");
        if (applicationExists)
        {
            Directory.CreateDirectory(application);
        }

        Directory.CreateDirectory(registered);
        if (winFormsExists)
        {
            File.WriteAllText(Path.Combine(registered, "GitExtensions.exe"), string.Empty);
        }

        string? persistedDirectory = null;
        bool readRegistration = false;
        bool valid = CheckSettingsLogic.SolveGitExtensionsDir(
            application + Path.DirectorySeparatorChar,
            GetInstallDirectory,
            path => persistedDirectory = path,
            canRegister: !portableWindows);

        valid.Should().Be(applicationExists);
        CheckSettingsLogic.IsExistingWinFormsInstallDirectory(registered).Should().Be(winFormsExists);
        readRegistration.Should().Be(applicationExists && !portableWindows);
        persistedDirectory.Should().Be(applicationExists && !winFormsExists && !portableWindows ? application : null);

        return;

        string GetInstallDirectory()
        {
            readRegistration = true;
            return registered;
        }
    }

    [Test]
    public void SolveLinuxToolsDir_should_keep_an_explicit_shell_directory_only_on_Windows()
    {
        string previousTools = AppSettings.LinuxToolsDir;
        try
        {
            File.WriteAllText(Path.Combine(_directory, "sh.exe"), string.Empty);
            AppSettings.LinuxToolsDir = Path.Join(_directory, "stale");

            CheckSettingsLogic.SolveLinuxToolsDir(_directory).Should().BeTrue();
            Path.TrimEndingDirectorySeparator(AppSettings.LinuxToolsDir).Should().Be(OperatingSystem.IsWindows() ? _directory : string.Empty);
        }
        finally
        {
            AppSettings.LinuxToolsDir = previousTools;
        }
    }

    [Test]
    [Platform(Include = "Win")]
    [TestCase("bin", true)]
    [TestCase("bin", false)]
    [TestCase("cmd", true)]
    public void SolveLinuxToolsDir_should_find_the_shell_next_to_the_selected_Git_installation(string executableDirectory, bool hasUsrBin)
    {
        string gitDirectory = Path.Combine(_directory, executableDirectory);
        string shellDirectory = hasUsrBin ? Path.Combine(_directory, "usr", "bin") : Path.Combine(_directory, "bin");
        Directory.CreateDirectory(gitDirectory);
        Directory.CreateDirectory(shellDirectory);
        string git = Path.Combine(gitDirectory, "git.exe");
        File.WriteAllText(git, string.Empty);
        File.WriteAllText(Path.Combine(shellDirectory, "sh.exe"), string.Empty);

        string? previousPath = Environment.GetEnvironmentVariable("PATH");
        string previousTools = AppSettings.LinuxToolsDir;
        try
        {
            Environment.SetEnvironmentVariable("PATH", _directory);
            AppSettings.GitCommandValue = git;
            AppSettings.LinuxToolsDir = string.Empty;

            CheckSettingsLogic.SolveLinuxToolsDir().Should().BeTrue();

            Path.TrimEndingDirectorySeparator(AppSettings.LinuxToolsDir).Should().Be(shellDirectory);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            AppSettings.LinuxToolsDir = previousTools;
        }
    }

    [Test]
    public void SolveGitCommand_should_consume_the_installation_environment_and_prefer_bin_before_cmd()
    {
        string executable = FindGit();
        string expected;
        if (OperatingSystem.IsWindows())
        {
            string root = FindInstallationRoot(executable);
            _junction = Path.Combine(_directory, "selected Git");
            ProcessStartInfo link = new("cmd.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            link.ArgumentList.Add("/c");
            link.ArgumentList.Add("mklink");
            link.ArgumentList.Add("/J");
            link.ArgumentList.Add(_junction);
            link.ArgumentList.Add(root);
            using Process process = Process.Start(link)!;
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            process.ExitCode.Should().Be(0, output + error);
            Environment.SetEnvironmentVariable("GITEXT_GIT", _junction + Path.DirectorySeparatorChar);
            expected = Path.Combine(_junction, "bin", "git.exe");
        }
        else
        {
            Environment.SetEnvironmentVariable("GITEXT_GIT", Path.Combine(_directory, "unused Windows installation"));
            expected = executable;
        }

        AppSettings.GitCommandValue = Path.Combine(_directory, "missing-git");
        bool found = CheckSettingsLogic.SolveGitCommand(OperatingSystem.IsWindows() ? null : executable);

        found.Should().BeTrue();
        AppSettings.GitCommandValue.Should().Be(expected);
        new Executable(AppSettings.GitCommand).GetOutput("--version").Should().StartWith("git version ");
    }

    [Test]
    public void SolveGitCommand_should_prefer_the_explicit_existing_executable()
    {
        string executable = FindGit();
        Environment.SetEnvironmentVariable("GITEXT_GIT", Path.Combine(_directory, "missing installation") + Path.DirectorySeparatorChar);
        AppSettings.GitCommandValue = Path.Combine(_directory, "missing-git");

        CheckSettingsLogic.SolveGitCommand(executable).Should().BeTrue();

        AppSettings.GitCommandValue.Should().Be(executable);
        new Executable(AppSettings.GitCommand).GetOutput("--version").Should().StartWith("git version ");
    }

    private static string FindGit()
    {
        PathUtil.TryFindFullPath(OperatingSystem.IsWindows() ? "git.exe" : "git", out string? path)
            .Should().BeTrue("the application test assembly requires Git");
        return path!;
    }

    private static string FindInstallationRoot(string executable)
    {
        DirectoryInfo? directory = new FileInfo(executable).Directory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "bin", "git.exe"))
                && File.Exists(Path.Combine(directory.FullName, "cmd", "git.exe")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"Git for Windows installation root was not found above {executable}.");
    }
}
