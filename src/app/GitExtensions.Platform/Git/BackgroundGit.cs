using System.Diagnostics;
using System.Text;
using GitCommands;
using GitCommands.Logging;
using GitCommands.Utils;
using GitExtensions.Extensibility;
using GitUI;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Runs the Git commands issued by the Background Fetch schedule without interactive authentication.
/// </summary>
public static class BackgroundGit
{
    /// <summary>
    ///  Runs a Git command with the repository's executable and a noninteractive child environment.
    /// </summary>
    public static ExecutionResult Execute(IExecutable executable, ArgumentString arguments)
        => ThreadHelper.JoinableTaskFactory.Run(() => ExecuteAsync(executable, arguments));

    private static async Task<ExecutionResult> ExecuteAsync(IExecutable executable, ArgumentString arguments)
    {
        EnvironmentConfiguration.SetEnvironmentVariables();

        string gitArguments = arguments.ToString().Replace("$QUOTE$", "\\\"", StringComparison.Ordinal);
        ProcessStartInfo start = new(executable.Command, executable.PrefixArguments + gitArguments)
        {
            WorkingDirectory = executable.WorkingDir,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        ConfigureEnvironment(start);

        ProcessOperation operation = CommandLog.LogProcessStart($"{start.FileName} {executable.PrefixArguments}".Trim(), gitArguments, start.WorkingDirectory);
        try
        {
            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Git could not start.");
            operation.SetProcessId(process.Id);
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            string standardError = await error.ConfigureAwait(false);
            operation.LogProcessEnd(process.ExitCode, standardError);
            return new(executable, arguments, await output.ConfigureAwait(false), standardError, process.ExitCode);
        }
        catch (Exception exception)
        {
            operation.LogProcessEnd(exception);
            throw;
        }
    }

    private static void ConfigureEnvironment(ProcessStartInfo start)
    {
        Dictionary<string, string> overrides = new(StringComparer.Ordinal)
        {
            [GitProcessEnvironment.MayUnlockKeyring] = "0",
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_ASKPASS"] = string.Empty,
            ["GCM_INTERACTIVE"] = "never",
            ["SSH_ASKPASS_REQUIRE"] = "never",
        };

        if (start.Environment.TryGetValue("WSLENV", out string? current) && !string.IsNullOrEmpty(current))
        {
            overrides["WSLENV"] = current;
        }

        string[] forwarded = [.. overrides.Keys.Where(key => key != "WSLENV")];
        overrides.ForwardEnvironmentVariableToWsl(start.WorkingDirectory, forwarded);
        foreach ((string key, string value) in overrides)
        {
            start.Environment[key] = value;
        }
    }
}
