using System.Diagnostics;
using System.Text;
using GitCommands;
using GitCommands.Git.Extensions;
using GitExtensions.Extensibility;

namespace GitExtensionsTests;

[TestFixture]
public sealed class ProcessExtensionsTests
{
    [Test]
    [Platform(Include = "Linux")]
    public async Task Executable_should_drain_inherited_stderr_after_exit_and_dispose()
    {
        const string script = "-c \"exec 3<&0; (read release <&3; head -c 262144 /dev/zero >&2 && printf 'written\\n') & exit 0\"";
        TimeSpan timeout = TimeSpan.FromSeconds(5);
        IExecutable executable = new Executable("/bin/sh");
        using IProcess process = executable.Start(script, redirectInput: true, redirectOutput: true, outputEncoding: Encoding.UTF8);
        using StreamWriter release = process.StandardInput;
        using StreamReader result = process.StandardOutput;

        // The shared wrapper bounds its stderr drain and reports the bound as a TimeoutException while
        // the background child still holds stderr open, instead of truncating the diagnostic.
        Func<Task> waitForExit = () => process.WaitForExitAsync().WaitAsync(timeout);
        await waitForExit.Should().ThrowAsync<TimeoutException>();
        process.Dispose();

        // Release the child only after disposal and write more than a Linux pipe can buffer by default.
        await release.WriteLineAsync("release").WaitAsync(timeout);
        await release.FlushAsync().WaitAsync(timeout);
        (await result.ReadLineAsync().WaitAsync(timeout)).Should().Be("written");
        (await result.ReadLineAsync().WaitAsync(timeout)).Should().BeNull();

        // The bounded drain never records the diagnostic, so the shared wrapper reports it as unredirected.
        Func<string> standardError = () => process.StandardError;
        standardError.Should().Throw<InvalidOperationException>();
    }

    [Test]
    public async Task TerminateTree_should_kill_a_linux_process_group()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Ignore("Linux process groups are required for this test.");
        }

        using Process process = new()
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                RedirectStandardOutput = true,
                UseShellExecute = false,
            },
        };
        process.StartInfo.ArgumentList.Add("-c");
        process.StartInfo.ArgumentList.Add(
            "orphan=$(bash -c 'sleep 100 >/dev/null 2>&1 & echo $!; disown'); "
            + "sleep 100 & child=$!; echo \"$$ $(ps -o pgid= -p $$) $orphan $child\"; wait");

        List<int> childProcessIds = [];
        bool started = false;
        try
        {
            process.StartInOwnProcessGroup().Should().BeTrue();
            started = true;
            string? processIds = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            int[] ids = processIds!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
            ids.Should().HaveCount(4);
            ids[0].Should().Be(process.Id);
            ids[1].Should().Be(process.Id, "setsid should make the command its process-group leader");
            childProcessIds.AddRange(ids[2..]);

            process.TerminateTree();

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            SpinWait.SpinUntil(
                () => childProcessIds.All(ProcessTestHelper.HasExited),
                TimeSpan.FromSeconds(5)).Should().BeTrue();
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            foreach (int processId in childProcessIds.Where(processId => !ProcessTestHelper.HasExited(processId)))
            {
                Process.GetProcessById(processId).Kill();
            }
        }
    }
}
