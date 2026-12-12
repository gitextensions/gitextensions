using System.ComponentModel;
using System.Text;
using GitCommands;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitUI;
using Microsoft.VisualStudio.Threading;

namespace GitCommandsTests;

public sealed class ExecutableTests
{
    [SetUp]
    public void SetUp()
    {
    }

    [TearDown]
    public void TearDown()
    {
    }

    [Test]
    [TestCase(true)]
    [TestCase(false)]
    [NonParallelizable]
    public void Process_start_failure_should_rethrow_without_leaking_an_unobserved_exit_task(bool missingExecutable)
    {
        string missingPath = Path.Combine(Path.GetTempPath(), $"GitExtensions.StartFailure-{Guid.NewGuid():N}");
        int unobservedFaultCount = 0;
        void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(exception => exception.Message.Contains(missingPath, StringComparison.Ordinal)))
            {
                Interlocked.Increment(ref unobservedFaultCount);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        try
        {
            IExecutable executable = missingExecutable
                ? new Executable(missingPath)
                : new Executable(Environment.ProcessPath!, missingPath);
            Action start = () => executable.Start();
            start.Should().Throw<ExternalOperationException>().Which.InnerException
                .Should().BeOfType<Win32Exception>().Which.Message.Should().Contain(missingPath);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            unobservedFaultCount.Should().Be(0, "the constructor rethrows the startup error and cannot publish its exit task");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }
    }

    [Test]
    public async Task Process_shall_be_killed_on_cancellation()
    {
        TimeSpan cancelDelay = TimeSpan.FromSeconds(1);

        await TaskScheduler.Default;

        using CancellationTokenSource cts = new();

        // start a process running for seconds
        (string fileName, string arguments) = GetLongRunningCommand((int)cancelDelay.TotalSeconds + 60);
        IExecutable executable = new Executable(fileName);
        IProcess process = executable.Start(arguments, cancellationToken: cts.Token);
        DateTime startedAt = DateTime.Now;

        // cancel after delay
        await Task.Delay(cancelDelay);
        await cts.CancelAsync();

        // the process is killed on dispose but not before
        using (CancellationTokenSource ctsWaitExit = new())
        {
            try
            {
                ctsWaitExit.CancelAfter(cancelDelay);
                int exitCode = await process.WaitForExitAsync(ctsWaitExit.Token);
                Assert.Fail($"should not have exited, received: {exitCode}");
            }
            catch (OperationCanceledException)
            {
            }
        }

        process.Dispose();

        TimeSpan durationWaitTimeout = DateTime.Now - startedAt;
        durationWaitTimeout.Should().BeGreaterThan(1.5 * cancelDelay).And.BeLessThan(4 * cancelDelay);

        CommandLogEntry? cmd = CommandLog.Commands.LastOrDefault();
        (cmd?.Exception?.Message).Should().Be("Process killed");
    }

    [Test]
    [Platform(Include = "Win")]
    public async Task Process_descendants_shall_be_killed_on_cancellation()
    {
        string workingDirectory = Path.Combine(Path.GetTempPath(), $"GitExtensions.ExecutableTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workingDirectory);
        try
        {
            using CancellationTokenSource cancellationTokenSource = new();
            IExecutable executable = new Executable("cmd.exe", workingDirectory);
            Task<ExecutionResult> executionTask = executable.ExecuteAsync(
                "/c ping -n 60 127.0.0.1",
                cancellationToken: cancellationTokenSource.Token);

            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await cancellationTokenSource.CancelAsync();

            try
            {
                await executionTask.ConfigureAwaitRunInline();
                Assert.Fail("the canceled process should not complete successfully");
            }
            catch (OperationCanceledException)
            {
            }

            Action deleteWorkingDirectory = () => Directory.Delete(workingDirectory, recursive: true);
            deleteWorkingDirectory.Should().NotThrow("the canceled process tree must release its working directory");
        }
        finally
        {
            if (Directory.Exists(workingDirectory))
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
        }
    }

    [Test]
    public async Task WaitForProcessExitAsync_shall_return_latest_after_timeout()
    {
        TimeSpan halfRuntime = TimeSpan.FromSeconds(3);

        await TaskScheduler.Default;

        // start a process running for seconds
        (string fileName, string arguments) = GetLongRunningCommand(((int)halfRuntime.TotalSeconds * 2) + 1);
        IExecutable executable = new Executable(fileName);
        using IProcess process = executable.Start(arguments);

        // wait for process exit, but cancel the wait while the process is still running
        using CancellationTokenSource cts = new();
        DateTime startedAt = DateTime.Now;
        cts.CancelAfter(halfRuntime);
        try
        {
            await process.WaitForExitAsync(cts.Token); // may or may not throw on cancel
        }
        catch (OperationCanceledException)
        {
            // ignore
        }

        TimeSpan durationWaitTimeout = DateTime.Now - startedAt;
        durationWaitTimeout.Should().BeGreaterThan(0.5 * halfRuntime).And.BeLessThan(1.5 * halfRuntime);

        // wait for process exit without cancellation
        await process.WaitForExitAsync(CancellationToken.None);

        TimeSpan durationExit = DateTime.Now - startedAt;
        durationExit.Should().BeGreaterThan(1.5 * halfRuntime).And.BeLessThan(2.5 * halfRuntime);
    }

    [Test]
    public async Task ExecuteAsync_shall_return_latest_after_timeout([ValueSource(nameof(LongRunningExecutables))] string exeFile)
    {
        const int cancelDelay = 1000;
        const int exitDelay = cancelDelay;
        const int minRuntime = cancelDelay + exitDelay;
        // cmd.exe with no arguments exits immediately when stdin is not a terminal (e.g., on CI runners).
        // Run a subcommand that blocks for the required duration instead.
        string arguments = exeFile.Contains("ping") ? $"-n {(minRuntime / 1000) + 2} 127.0.0.1"
                         : exeFile.Contains("cmd") ? $"/c ping -n {(minRuntime / 1000) + 2} 127.0.0.1"
                         : $"-c \"sleep {(minRuntime / 1000) + 2}\"";

        using CancellationTokenSource cancellationTokenSource = new();
        CancellationToken cancellationToken = cancellationTokenSource.Token;
        IExecutable executable = new Executable(exeFile);

        Exception? exception = null;
        ExecutionResult? executionResult = null;
        async Task ExecuteAsync()
        {
            try
            {
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                executionResult = await executable.ExecuteAsync(arguments, outputEncoding: Encoding.Default, cancellationToken: cancellationToken);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }

        _ = ThreadHelper.JoinableTaskFactory.RunAsync(ExecuteAsync, JoinableTaskCreationOptions.LongRunning);

        await Task.Delay(cancelDelay);
        await cancellationTokenSource.CancelAsync();
        await Task.Delay(exitDelay);

        exception.Should().NotBeNull();
        exception.Should().BeAssignableTo<OperationCanceledException>();
        executionResult.Should().BeNull();
    }

    [Test]
    [Platform(Exclude = "Win")]
    public async Task WaitForExitAsync_should_preserve_stderr_without_waiting_for_a_background_child()
    {
        const string diagnostic = "fatal: fast failure";
        // The background child holds stderr open until this test closes the inherited stdin pipe.
        const string script = "-c \"exec 3<&0; (read release <&3) >/dev/null & printf 'fatal: fast failure\\n' >&2; exit 23\"";
        IExecutable executable = new Executable("/bin/sh");
        using IProcess process = executable.Start(script, redirectInput: true);
        try
        {
            Func<Task> wait = () => process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            var failure = await wait.Should().ThrowAsync<ExternalOperationException>();
            failure.Which.InnerException.Should().BeOfType<Exception>().Which.Message.Should().Be(diagnostic);
            process.StandardError.Should().Be(diagnostic + "\n");
        }
        finally
        {
            process.StandardInput.Close();
        }
    }

    private static IEnumerable<string> LongRunningExecutables
        => OperatingSystem.IsWindows() ? ["cmd.exe", "ping.exe"] : ["/bin/sh"];

    private static (string FileName, string Arguments) GetLongRunningCommand(int seconds)
        => OperatingSystem.IsWindows()
            ? ("ping.exe", $"-n {seconds} 127.0.0.1")
            : ("/bin/sh", $"-c \"sleep {seconds}\"");
}
