using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Host;
using Microsoft.Win32;

namespace GitExtensions.Platform.Ssh;

/// <summary>
///  Provides the Windows PuTTY process operations used by the application.
/// </summary>
internal static class PuttyTools
{
    [SupportedOSPlatformGuard("windows")]
    internal static bool Available => AppPlatform.IsWindows;

    internal static bool IsPlink => Available && GitSshHelpers.IsPlink;

    internal static void StartUtility(Func<string> getValidatedExecutable, string workingDirectory)
    {
        if (!Available)
        {
            return;
        }

        StartUtility(getValidatedExecutable(), workingDirectory);
    }

    internal static PuttyAgentMode GetAgentMode(Action validateContext)
    {
        if (!Available)
        {
            return PuttyAgentMode.Unavailable;
        }

        validateContext();
        return IsPlink ? PuttyAgentMode.Configured : PuttyAgentMode.NotConfigured;
    }

    internal static IEnumerable<string> GetInstallDirectories(Action reportAccessError)
    {
        if (!Available)
        {
            yield break;
        }

        string? configured = Environment.GetEnvironmentVariable("GITEXT_PUTTY");
        if (!string.IsNullOrEmpty(configured))
        {
            yield return configured;
        }

        string? programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        string? programFilesX86 = Environment.Is64BitOperatingSystem
            ? Environment.GetEnvironmentVariable("ProgramFiles(x86)")
            : null;
        if (!string.IsNullOrEmpty(programFiles))
        {
            yield return Path.Join(programFiles, "PuTTY");
            yield return Path.Join(programFiles, "TortoiseGit", "bin");
            yield return Path.Join(programFiles, "TortoiseSvn", "bin");
        }

        if (!string.IsNullOrEmpty(programFilesX86))
        {
            yield return Path.Join(programFilesX86, "PuTTY");
            yield return Path.Join(programFilesX86, "TortoiseGit", "bin");
            yield return Path.Join(programFilesX86, "TortoiseSvn", "bin");
        }

        string? registryLocation = WindowsRegistry.ReadString(
            Registry.LocalMachine,
            "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\PuTTY_is1",
            "InstallLocation", reportAccessError);
        if (!string.IsNullOrEmpty(registryLocation))
        {
            yield return registryLocation;
        }
    }

    internal static void StartUtility(string executable, string workingDirectory)
        => new Executable(executable, workingDirectory).Start();

    internal static bool LoadKey(IExecutable pageant, string key)
        => pageant.RunCommand(key.Quote(), throwOnErrorExit: false);

    internal static void StartAgent(IExecutable pageant)
    {
        IProcess process = pageant.Start();
        process.WaitForInputIdle();
    }

    internal static bool IsAgentRunning(string pageantPath)
    {
        string name = Path.GetFileNameWithoutExtension(pageantPath);
        Process[] processes = Process.GetProcessesByName(name);
        try
        {
            return processes.Length != 0;
        }
        finally
        {
            foreach (Process process in processes)
            {
                process.Dispose();
            }
        }
    }

    internal static async Task<bool> ConnectAsync(IExecutable executable, string plinkPath, string host)
    {
        host = GetPlinkCompatibleUrl(host);
        string args = $"/k \"\"{plinkPath}\" -T {host}\"";
        using IProcess process = executable.Start(args, createWindow: true, redirectInput: false, redirectOutput: false, outputEncoding: null);
        return await process.WaitForExitAsync().ConfigureAwait(false) == 0;
    }

    /// <summary>
    ///  Transforms the given input Url to make it compatible with Plink, if necessary.
    /// </summary>
    internal static string GetPlinkCompatibleUrl(string inputUrl)
    {
        // We don't need putty for http:// links and git@... urls are already usable.
        // But ssh:// urls can cause problems
        if (!inputUrl.StartsWith("ssh") || !Uri.IsWellFormedUriString(inputUrl, UriKind.Absolute))
        {
            return inputUrl.Quote();
        }

        // Turn ssh://user@host/path into user@host:path, which works better
        Uri uri = new(inputUrl, UriKind.Absolute);
        StringBuilder fixedUrl = new();
        if (!uri.IsDefaultPort)
        {
            fixedUrl.Append("-P ").Append(uri.Port).Append(' ');
        }

        fixedUrl.Append('"');
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            fixedUrl.Append(uri.UserInfo).Append('@');
        }

        fixedUrl.Append(uri.Host).Append(':').Append(uri.LocalPath, 1, uri.LocalPath.Length - 1)
            .Append('"');
        return fixedUrl.ToString();
    }
}

internal enum PuttyAgentMode
{
    Unavailable,
    NotConfigured,
    Configured,
}
