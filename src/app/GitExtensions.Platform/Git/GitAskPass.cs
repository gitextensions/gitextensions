using System.Runtime.InteropServices;
using GitExtensions.Platform.Host;
using Microsoft.Win32.SafeHandles;

namespace GitExtensions.Platform.Git;

/// <summary>
///  Makes the application available as Git and OpenSSH's fallback prompt outside Flatpak.
/// </summary>
internal static partial class GitAskPass
{
    private const string Marker = "GITEXTENSIONS_ASKPASS";
    private const string SshAskPass = "SSH_ASKPASS";
    private const string OriginalSshAskPass = "GITEXTENSIONS_ORIGINAL_SSH_ASKPASS";
    private static bool _captured;
    private static string? _inheritedSshAskPass;

    // In a prompt process Git inherits even native renderer diagnostics through descriptor 2.
    internal static void SilencePromptDiagnostics()
    {
        if (AppPlatform.IsLinux)
        {
            using SafeFileHandle sink = File.OpenHandle("/dev/null", FileMode.Open, FileAccess.Write);
            _ = DuplicateDescriptor(sink, 2);
        }
    }

    [LibraryImport("libc", EntryPoint = "dup2")]
    private static partial int DuplicateDescriptor(SafeFileHandle source, int destination);

    internal static string? GetPrompt(string[] args)
        => GetPrompt(Environment.ProcessPath, args);

    internal static void Initialize()
    {
        string executable = Path.Combine(AppContext.BaseDirectory, ExecutableName);
        Initialize(File.Exists(executable) ? executable : null);
    }

    private static string ExecutableName => AppPlatform.IsWindows
        ? "GitExtensions.Avalonia.AskPass.exe"
        : "GitExtensions.Avalonia.AskPass";

    private static string? GetPrompt(string? processPath, string[] args)
        => args is [string prompt]
            && Environment.GetEnvironmentVariable(Marker) == "1"
            && FileSystemPath.Comparer.Equals(Path.GetFileName(processPath), ExecutableName)
                ? prompt
                : null;

    internal static void RestoreInheritedEnvironment(IDictionary<string, string?> environment)
    {
        environment.Remove(Marker);
        environment.Remove(OriginalSshAskPass);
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

    private static void Initialize(string? executable)
    {
        if (AppPlatform.IsFlatpak)
        {
            return;
        }

        // The marker identifies a saved value even when the original variable was absent.
        _inheritedSshAskPass = Environment.GetEnvironmentVariable(Marker) == "1"
            ? Environment.GetEnvironmentVariable(OriginalSshAskPass)
            : Environment.GetEnvironmentVariable(SshAskPass);
        _captured = true;
        Environment.SetEnvironmentVariable(OriginalSshAskPass, _inheritedSshAskPass);
        Environment.SetEnvironmentVariable(Marker, "1");

        // Git checks GIT_ASKPASS and core.askPass before falling back to SSH_ASKPASS.
        if (!string.IsNullOrEmpty(_inheritedSshAskPass)
            && (AppPlatform.IsWindows || _inheritedSshAskPass != "ssh-askpass"))
        {
            executable = _inheritedSshAskPass;
        }

        Environment.SetEnvironmentVariable(SshAskPass, executable ?? _inheritedSshAskPass);
    }

    internal static class TestAccessor
    {
        internal static string? GetPrompt(string? processPath, params string[] args)
            => GitAskPass.GetPrompt(processPath, args);

        internal static IDisposable Initialize(string? executable)
        {
            IDisposable restore = Capture();
            GitAskPass.Initialize(executable);
            return restore;
        }

        internal static IDisposable Capture() => new RestoreCapture(_captured, _inheritedSshAskPass);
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
