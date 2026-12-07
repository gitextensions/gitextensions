using System.Diagnostics;
using System.Text;
using GitCommands.Git;

namespace GitCommandsTests.Git;

// Executes the generated wrapper scripts with real shells (the ones shipped with Git for Windows, or the host's),
// to verify behaviour that the string-based tests in GitExecutorTests cannot: that the rc file is run exactly once
// and that its output never reaches the command's output, and that a missing optional rc file does not abort the command.
[TestFixture]
public class WslCommandBuilderExecutionTests
{
    private const string CommandOutput = "COMMAND-OUTPUT";

    private string _home = null!;

    [SetUp]
    public void SetUp()
    {
        _home = Path.Combine(Path.GetTempPath(), "GitExtensions_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_home);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    [Test]
    public async Task Bash_wrapper_runs_noisy_bashrc_once_and_keeps_its_output_out_of_the_command_output()
    {
        string bash = FindShell("bash");

        File.WriteAllText(Path.Combine(_home, ".bashrc"), NoisyRcContent, new UTF8Encoding(false));

        (int exitCode, string stdout, string stderr) = await RunWrapper(
            bash,
            WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper("/bin/bash")!.Value.Wrapper,
            WslCommandBuilder.TestAccessor.BashArguments.Split(' '));

        exitCode.Should().Be(0, stderr);
        stdout.Trim().Should().Be(CommandOutput);
        stderr.Should().NotContain("RC-STDERR");
        ReadCounter().Should().Be(1, "the rc file must be run only by the wrapper's redirected `source`, not also by bash's automatic rc loading");
    }

    [Test]
    public async Task Posix_sh_wrapper_runs_noisy_profile_once_and_keeps_its_output_out_of_the_command_output()
    {
        string sh = FindShell("dash", "sh");

        File.WriteAllText(Path.Combine(_home, ".profile"), NoisyRcContent, new UTF8Encoding(false));

        (int exitCode, string stdout, string stderr) = await RunWrapper(
            sh,
            WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper("/bin/sh")!.Value.Wrapper);

        exitCode.Should().Be(0, stderr);
        stdout.Trim().Should().Be(CommandOutput);
        stderr.Should().NotContain("RC-STDERR");
        ReadCounter().Should().Be(1);
    }

    [Test]
    public async Task Posix_sh_wrapper_still_runs_the_command_when_profile_is_absent()
    {
        string sh = FindShell("dash", "sh");

        File.Exists(Path.Combine(_home, ".profile")).Should().BeFalse();

        (int exitCode, string stdout, string stderr) = await RunWrapper(
            sh,
            WslCommandBuilder.TestAccessor.GetConfigFileAndWrapper("/bin/sh")!.Value.Wrapper);

        exitCode.Should().Be(0, stderr);
        stdout.Trim().Should().Be(CommandOutput);
    }

    private static string NoisyRcContent
        => "echo RC-STDOUT\necho RC-STDERR >&2\necho x >> \"$HOME/rc-counter\"\n";

    private int ReadCounter()
    {
        string path = Path.Combine(_home, "rc-counter");
        return File.Exists(path) ? File.ReadAllLines(path).Count(static l => l.Trim().Length > 0) : 0;
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunWrapper(string shell, string wrapper, params string[] shellArguments)
    {
        // The wrapper is escaped for a Windows command line (\" for a literal quote); ArgumentList does its own escaping.
        wrapper = wrapper.Replace("\\\"", "\"");

        ProcessStartInfo startInfo = new(shell)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _home
        };
        foreach (string argument in shellArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(wrapper);
        startInfo.ArgumentList.Add("echo"); // $0
        startInfo.ArgumentList.Add(CommandOutput); // $@

        startInfo.Environment["HOME"] = _home;
        // `exec echo` needs coreutils on the PATH; for the Git for Windows shells they live next to the shell binary.
        startInfo.Environment["PATH"] = Path.GetDirectoryName(shell) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        startInfo.Environment.Remove("ENV");
        startInfo.Environment.Remove("BASH_ENV");

        using Process process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail("The shell did not finish within 30 seconds.");
        }

        return (process.ExitCode, await stdout, await stderr);
    }

    // Looks the shell up in the Git for Windows installation (bin and usr\bin) and in the usual POSIX locations.
    private static string FindShell(params string[] names)
    {
        List<string> directories = [];
        foreach (string? programFiles in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432") })
        {
            if (!string.IsNullOrEmpty(programFiles))
            {
                directories.Add(Path.Combine(programFiles, "Git", "usr", "bin"));
                directories.Add(Path.Combine(programFiles, "Git", "bin"));
            }
        }

        directories.Add("/bin");
        directories.Add("/usr/bin");

        foreach (string name in names)
        {
            foreach (string directory in directories)
            {
                foreach (string candidate in new[] { Path.Combine(directory, name + ".exe"), Path.Combine(directory, name) })
                {
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        Assert.Ignore($"No {string.Join("/", names)} shell found; skipping the execution test.");
        return null!;
    }
}
