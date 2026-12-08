using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using GitExtensions.Platform.Host;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Installs a private, executable Git askpass launcher for an unconfined Linux session.
/// </summary>
public static class LinuxAskPass
{
    private const string AskPassVariable = "GIT_ASKPASS";
    private const string CoreAskPass = "core.askPass";
    private const string TerminalPromptVariable = "GIT_TERMINAL_PROMPT";
    private static bool? _hasInheritedAskPass;
    private static string? _installedLauncher;
    private static bool _terminalPromptOverridden;

    /// <summary>
    ///  Detects an explicit askpass before the application's Git environment is initialized.
    /// </summary>
    public static void CaptureInheritedEnvironment()
        => _hasInheritedAskPass = Environment.GetEnvironmentVariable(AskPassVariable) is not null
            || Environment.GetEnvironmentVariable("SSH_ASKPASS") is not null;

    /// <summary>
    ///  Adds the application prompt as the fallback when the user has no explicit askpass.
    /// </summary>
    /// <returns>Whether the launcher was installed.</returns>
    public static async Task<bool> InitializeAsync(string git)
    {
        if (!OperatingSystem.IsLinux() || AppPlatform.IsFlatpak || _hasInheritedAskPass == true
            || Environment.GetEnvironmentVariable(AskPassVariable) is not null
            || Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is not { Length: > 0 } runtime
            || !Path.IsPathFullyQualified(runtime) || !Directory.Exists(runtime)
            || Environment.ProcessPath is not { } processPath)
        {
            return false;
        }

        try
        {
            // Ignore the application's startup directory when looking for the user's default.
            ProcessStartInfo config = new(git) { WorkingDirectory = runtime };
            config.ArgumentList.Add("config");
            config.ArgumentList.Add("--get");
            config.ArgumentList.Add(CoreAskPass);
            HostQueryResult result = await HostProcess.QueryAsync(config, CancellationToken.None).ConfigureAwait(false);
            if (result.ExitCode != 1)
            {
                return false;
            }

            string executable = Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : processPath;
            string? entryAssembly = string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.Ordinal)
                ? Assembly.GetEntryAssembly()?.Location
                : null;
            string path = CreateLauncher(runtime, git, executable, entryAssembly);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveLauncher(path);
            Environment.SetEnvironmentVariable(AskPassVariable, path);
            _installedLauncher = path;
            if (Environment.GetEnvironmentVariable(TerminalPromptVariable) is null)
            {
                Environment.SetEnvironmentVariable(TerminalPromptVariable, "0");
                _terminalPromptOverridden = true;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception or PlatformNotSupportedException)
        {
            Trace.TraceWarning($"Could not install the Git credential prompt: {exception.Message}");
            return false;
        }
    }

    internal static void RestoreTerminalEnvironment(IDictionary<string, string?> environment)
    {
        if (_installedLauncher is not null && environment.TryGetValue(AskPassVariable, out string? current)
            && string.Equals(current, _installedLauncher, StringComparison.Ordinal))
        {
            environment.Remove(AskPassVariable);
            if (_terminalPromptOverridden)
            {
                environment.Remove(TerminalPromptVariable);
            }
        }
    }

    [SupportedOSPlatform("linux")]
    private static string CreateLauncher(string runtime, string git, string executable, string? entryAssembly)
    {
        const UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string parent = Path.Combine(runtime, "gitextensions");
        Directory.CreateDirectory(parent, privateMode);
        string instance = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(instance, privateMode);
        string path = Path.Combine(instance, "askpass");
        try
        {
            string app = GitProcessEnvironment.QuoteForShell(executable);
            if (!string.IsNullOrEmpty(entryAssembly))
            {
                app += " " + GitProcessEnvironment.QuoteForShell(entryAssembly);
            }

            // Git executes GIT_ASKPASS directly. Recheck core.askPass in Git's working directory
            // so a repository override added after startup still has priority.
            string script = $$"""
                #!/bin/sh
                configured=$({{GitProcessEnvironment.QuoteForShell(git)}} config --get {{CoreAskPass}} 2>/dev/null) || configured=
                if [ -n "$configured" ] && [ "$configured" != "$0" ]; then
                    exec "$configured" "$@"
                fi
                if [ "${{{GitProcessEnvironment.MayUnlockKeyring}}:-1}" = 0 ]; then
                    exit 1
                fi
                exec {{app}} --git-askpass "$@"
                """;
            using var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = privateMode,
            });
            using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.NewLine = "\n";
            writer.WriteLine(script.ReplaceLineEndings("\n"));
            return path;
        }
        catch
        {
            RemoveLauncher(path);
            throw;
        }
    }

    private static void RemoveLauncher(string path)
    {
        try
        {
            File.Delete(path);
            Directory.Delete(Path.GetDirectoryName(path)!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not remove the Git credential prompt: {exception.Message}");
        }
    }

    internal static class TestAccessor
    {
        [SupportedOSPlatform("linux")]
        internal static string CreateLauncher(string runtime, string git, string executable, string? entryAssembly = null)
            => LinuxAskPass.CreateLauncher(runtime, git, executable, entryAssembly);
    }
}
