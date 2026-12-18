using System.Diagnostics;
using System.Runtime.CompilerServices;
using CommonTestUtils;
using GitCommands;

namespace GitExtensionsTests;

[TestFixture]
public sealed class FlatpakCredentialScriptsTests
{
    [TestCase("bundled-ssh")]
    [TestCase("bundled-builtin")]
    [TestCase("bridge-host")]
    [TestCase("bridge-entry-missing")]
    [TestCase("bridge-no-helper")]
    [TestCase("bridge-denied")]
    [TestCase("bridge-no-host-git")]
    [TestCase("host-git-builtin")]
    [TestCase("host-git-no-helper")]
    [TestCase("host-git-helper")]
    [TestCase("host-git-no-env-leak")]
    [TestCase("host-git-no-env-leak")]
    public async Task Credential_wrappers_should_use_the_selected_storage_and_fall_back_to_the_built_in_one(string scenario)
    {
        string root = Path.Combine(Path.GetTempPath(), "GitExtensions.Credential-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            PathUtil.TryFindFullPath(OperatingSystem.IsWindows() ? "git.exe" : "git", out string? git).Should().BeTrue();
            string bash = OperatingSystem.IsWindows()
                ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(git)!, "..", "bin", "bash.exe")) : "/bin/bash";
            string source = GetSourceDirectory();
            ProcessStartInfo request = new(bash)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            request.ArgumentList.Add(Path.Combine(source, "FlatpakCredentialScriptsTests.sh"));
            request.ArgumentList.Add(root);
            request.ArgumentList.Add(Path.GetFullPath(Path.Combine(source, "..", "..", "..", "..", "eng", "avalonia", "flatpak")));
            request.ArgumentList.Add(git!);
            request.ArgumentList.Add(scenario);
            if (OperatingSystem.IsLinux())
            {
                request.Environment["GITEXTENSIONS_REAL_HELPER"] = Path.Combine(AppContext.BaseDirectory, "GitExtensions.Avalonia.dll");
            }

            using Process process = Process.Start(request)!;
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(45));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }

            process.ExitCode.Should().Be(0, "{0}\n{1}", await output, await error);
        }
        finally
        {
            Path.GetDirectoryName(root).Should().Be(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
            Path.GetFileName(root).Should().StartWith("GitExtensions.Credential-");
            TestDirectory.Delete(root);
        }
    }

    private static string GetSourceDirectory([CallerFilePath] string path = "")
        => Path.GetDirectoryName(path)!;
}
