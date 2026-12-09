using System.Diagnostics;
using System.Text;
using GitCommands;
using GitExtensions.Extensibility;

namespace GitExtensions.Platform.Ssh;

/// <summary>
///  Provides the Windows PuTTY process operations used by the application.
/// </summary>
internal static class PuttyTools
{
    internal static bool IsPlink => OperatingSystem.IsWindows() && GitSshHelpers.IsPlink;

    internal static void StartUtility(string executable, string workingDirectory)
        => new Executable(executable, workingDirectory).Start();

    internal static bool LoadKey(IExecutable pageant, string key)
        => pageant.RunCommand(key.Quote(), throwOnErrorExit: false);

    internal static void StartAgentIfNeeded(IExecutable pageant, string pageantPath)
    {
        string name = Path.GetFileNameWithoutExtension(pageantPath);
        Process[] processes = Process.GetProcessesByName(name);
        try
        {
            if (processes.Length == 0)
            {
                // NOTE we leave the process to dangle here
                IProcess process = pageant.Start();
                process.WaitForInputIdle();
            }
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
