using System.Diagnostics;
using CommonTestUtils;
using GitExtensions.Platform.Git;

namespace GitExtensionsTests;

[TestFixture]
public sealed class LinuxAskPassTests
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task CreateLauncher_should_run_the_configured_executable_or_the_application(bool configured)
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("The launcher is Linux-only.");
            return;
        }

        DirectoryInfo runtime = Directory.CreateTempSubdirectory("GitExtensions.AskPass-");
        try
        {
            string application = Path.Combine(runtime.FullName, "app's test executable");
            string userAskPass = Path.Combine(runtime.FullName, "user prompt");
            string git = Path.Combine(runtime.FullName, "Git executable");
            const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.WriteAllText(application, "#!/bin/sh\nprintf 'app: <%s>\\n' \"$@\"\n");
            File.WriteAllText(userAskPass, "#!/bin/sh\nprintf 'user: <%s>\\n' \"$@\"\n");
            File.WriteAllText(git, configured ? $"#!/bin/sh\nprintf '%s\\n' '{userAskPass}'\n" : "#!/bin/sh\nexit 1\n");
            File.SetUnixFileMode(application, privateMode);
            File.SetUnixFileMode(userAskPass, privateMode);
            File.SetUnixFileMode(git, privateMode);

            string launcher = LinuxAskPass.TestAccessor.CreateLauncher(runtime.FullName, git, application, "entry assembly.dll");
            File.GetUnixFileMode(launcher).Should().Be(privateMode);
            ProcessStartInfo request = new(launcher) { UseShellExecute = false, RedirectStandardOutput = true };
            const string prompt = "Password for 'https://example.test': ";
            request.ArgumentList.Add(prompt);

            using Process process = Process.Start(request)!;
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            process.ExitCode.Should().Be(0);
            output.Should().Be(configured ? $"user: <{prompt}>\n" : $"app: <entry assembly.dll>\napp: <--git-askpass>\napp: <{prompt}>\n");
        }
        finally
        {
            TestDirectory.Delete(runtime.FullName);
        }
    }
}
