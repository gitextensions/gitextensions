using System.CodeDom.Compiler;
using System.Text;
using GitCommands.Utils;

namespace GitCommandsTests.Utils;

public class WslUtilTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("wslpath --help")]
    [TestCase(@"/mnt/x/path/diff_command ""$(wslpath -aw ""$REMOTE"")"" ""$(wslpath -aw ""$LOCAL"")""")]
    public void AdaptDiffMergeToolCommandToWsl_should_leave_unsuitable_or_adapted_command_unchanged(string? commandLine)
    {
        Func<string, ExecutableKind> detectExecutable = _ => throw new NotImplementedException();
        WslUtil.TestAccessor.AdaptDiffMergeToolCommandToWsl(commandLine!, detectExecutable).Should().Be(commandLine);
    }

    [TestCase(@"command", ExecutableKind.LinuxElf)]
    [TestCase("./command", ExecutableKind.LinuxElf)]
    [TestCase("/usr/bin/command", ExecutableKind.LinuxElf)]
    [TestCase("command.sh", ExecutableKind.Script)]
    [TestCase(@"where\ ever/what\ ever", ExecutableKind.Unknown)]
    [TestCase(@"command_without_path", ExecutableKind.NotChecked)]
    public void AdaptDiffMergeToolCommandToWsl_should_leave_non_windows_executable_unchanged(string executablePath, ExecutableKind executableKind)
    {
        string commandLine = $@"""{executablePath}"" $LOCAL $REMOTE";
        Func<string, ExecutableKind> detectExecutable = passedCommandLine =>
            {
                passedCommandLine.Should().Be(commandLine);
                return executableKind;
            };

        WslUtil.TestAccessor.AdaptDiffMergeToolCommandToWsl(commandLine, detectExecutable).Should().Be(commandLine);
    }

    [Test]
    public void AdaptDiffMergeToolCommandToWsl_should_adapt_windows_path_and_placeholders()
    {
        string executablePath = @"X:\Program Files\DiffMerge\Tool.exe";
        string commandLine = $"'{executablePath}' $LOCAL $REMOTE";
        Func<string, ExecutableKind> detectExecutable = passedCommandLine =>
            {
                passedCommandLine.Should().Be(commandLine);
                return ExecutableKind.WindowsPe;
            };

        string adaptedExecutablePath = $"/mnt/{char.ToLower(executablePath[0])}{executablePath[2..].Replace('\\', '/')}";
        string expected = $@"'{adaptedExecutablePath}' $(wslpath -aw ""$LOCAL"") $(wslpath -aw ""$REMOTE"")";

        WslUtil.TestAccessor.AdaptDiffMergeToolCommandToWsl(commandLine, detectExecutable).Should().Be(expected);
    }

    [TestCase(@"C:\repo", false)]
    [TestCase(@"\\wsl$\Ubuntu\repo", true)]
    [TestCase(@"\\wsl.localhost\Ubuntu\repo", true)]
    public void ForwardEnvironmentVariableToWsl_should_forward_only_for_wsl_paths(string workingDir, bool shouldForward)
    {
        Dictionary<string, string> envVariables = [];

        envVariables.ForwardEnvironmentVariableToWsl(workingDir, "GIT_EDITOR", "GIT_SEQUENCE_EDITOR");

        envVariables.ContainsKey("WSLENV").Should().Be(shouldForward);
        if (shouldForward)
        {
            envVariables["WSLENV"].Should().Be("GIT_EDITOR:GIT_SEQUENCE_EDITOR");
        }
    }

    [Test]
    public void ForwardEnvironmentVariableToWsl_should_append_existing_wslenv_value()
    {
        Dictionary<string, string> envVariables = new()
        {
            ["WSLENV"] = "SYSTEMROOT/up"
        };

        envVariables.ForwardEnvironmentVariableToWsl(@"\\wsl$\Ubuntu\repo", "GIT_EDITOR");

        envVariables["WSLENV"].Should().Be("SYSTEMROOT/up:GIT_EDITOR");
    }
}
