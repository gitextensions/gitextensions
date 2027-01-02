using System.Diagnostics;
using AzureDevOpsIntegration;

namespace AzureDevOpsIntegrationTests;

public class ApiClientTests
{
    [Test]
    public void CreateCredentialFillStartInfo_should_not_let_the_credential_helper_prompt()
    {
        ProcessStartInfo startInfo = ApiClient.CreateCredentialFillStartInfo(gitExecutable: null);

        startInfo.Arguments.Should().Be("-c credential.interactive=false credential fill");
        startInfo.Environment["GIT_TERMINAL_PROMPT"].Should().Be("0");
        startInfo.Environment["GCM_INTERACTIVE"].Should().Be("never");
    }

    [TestCase("SSH_ASKPASS")]
    [TestCase("SSH_ASKPASS_REQUIRE")]
    [TestCase("DISPLAY")]
    public void CreateCredentialFillStartInfo_should_leave_the_ssh_askpass_variable_alone(string name)
    {
        // Prompting for an ssh passphrase is forced deliberately for interactive git operations
        ProcessStartInfo startInfo = ApiClient.CreateCredentialFillStartInfo(gitExecutable: null);

        string? inheritedValue = Environment.GetEnvironmentVariable(name);
        startInfo.Environment.TryGetValue(name, out string? value).Should().Be(inheritedValue is not null);
        value.Should().Be(inheritedValue);
    }

    [TestCase(null)]
    [TestCase("git")]
    public void CreateCredentialFillStartInfo_should_resolve_git_before_launch(string? gitExecutable)
    {
        string path = ApiClient.CreateCredentialFillStartInfo(gitExecutable).FileName;
        Path.IsPathFullyQualified(path).Should().BeTrue();
        Path.GetFileName(path).Should().Be("git.exe");
    }

    [TestCase(@"C:\Program Files\Git\cmd\git.exe", @"C:\Program Files\Git\cmd\git.exe")]
    public void CreateCredentialFillStartInfo_should_use_the_configured_git_executable(string? gitExecutable, string expected)
    {
        ApiClient.CreateCredentialFillStartInfo(gitExecutable).FileName.Should().Be(expected);
    }

    [Test]
    public void CreateCredentialFillStartInfo_should_not_show_a_window()
    {
        ProcessStartInfo startInfo = ApiClient.CreateCredentialFillStartInfo(gitExecutable: null);

        startInfo.CreateNoWindow.Should().BeTrue();
        startInfo.UseShellExecute.Should().BeFalse();
        startInfo.RedirectStandardInput.Should().BeTrue();
        startInfo.RedirectStandardOutput.Should().BeTrue();
    }
}
