using System.Reflection;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Makes the application available as Git and OpenSSH's fallback prompt outside Flatpak.
/// </summary>
internal static class GitAskPass
{
    private const string Marker = "GITEXTENSIONS_ASKPASS";
    private const string SshAskPass = "SSH_ASKPASS";
    private static bool _captured;
    private static string? _inheritedSshAskPass;

    internal static string? GetPrompt(string[] args)
        => args is [string prompt] && Environment.GetEnvironmentVariable(Marker) == "1" ? prompt : null;

    internal static void Initialize()
        => Initialize(Environment.ProcessPath, Assembly.GetEntryAssembly()?.Location, Environment.GetEnvironmentVariable("APPIMAGE"));

    internal static void RestoreInheritedEnvironment(IDictionary<string, string?> environment)
    {
        environment.Remove(Marker);
        if (!_captured)
        {
            return;
        }

        if (_inheritedSshAskPass is null)
        {
            environment.Remove(SshAskPass);
        }
        else
        {
            environment[SshAskPass] = _inheritedSshAskPass;
        }
    }

    private static void Initialize(string? processPath, string? entryAssembly, string? appImage)
    {
        if (AppPlatform.IsFlatpak)
        {
            return;
        }

        // Capture before the shared Git startup can assign its own SSH_ASKPASS.
        _inheritedSshAskPass = Environment.GetEnvironmentVariable(SshAskPass);
        _captured = true;
        if (!string.IsNullOrEmpty(_inheritedSshAskPass)
            && (AppPlatform.IsWindows || _inheritedSshAskPass != "ssh-askpass"))
        {
            return;
        }

        string? executable = GetExecutable(processPath, entryAssembly, appImage);
        if (executable is not null)
        {
            // Git checks GIT_ASKPASS and core.askPass before falling back to SSH_ASKPASS.
            Environment.SetEnvironmentVariable(SshAskPass, executable);
            Environment.SetEnvironmentVariable(Marker, "1");
        }
    }

    private static string? GetExecutable(string? processPath, string? entryAssembly, string? appImage)
    {
        if (!string.IsNullOrEmpty(appImage))
        {
            return appImage;
        }

        if (!string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        // Git and OpenSSH accept an executable path only. Find the native app host for a DLL launch.
        string? appHost = Path.ChangeExtension(entryAssembly, AppPlatform.IsWindows ? ".exe" : null);
        return File.Exists(appHost) ? appHost : null;
    }

    internal static class TestAccessor
    {
        internal static IDisposable Initialize(string? processPath, string? entryAssembly = null, string? appImage = null)
        {
            bool captured = _captured;
            string? inherited = _inheritedSshAskPass;
            GitAskPass.Initialize(processPath, entryAssembly, appImage);
            return new RestoreCapture(captured, inherited);
        }
    }

    private sealed class RestoreCapture(bool captured, string? inherited) : IDisposable
    {
        public void Dispose()
        {
            _captured = captured;
            _inheritedSshAskPass = inherited;
        }
    }
}
