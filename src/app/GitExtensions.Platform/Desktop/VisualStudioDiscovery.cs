using System.Runtime.Versioning;
using GitCommands;
using GitExtensions.Extensibility;

namespace GitExtensions.Platform.Desktop;

// parity-scaffolding: substitute external I/O while exercising the original static initialization path.
internal static class VisualStudioDiscovery
{
    [SupportedOSPlatformGuard("windows")]
    internal static bool Supported => AppPlatform.IsWindows;

    // parity-scaffolding: replace only external installer-location and process I/O in discovery tests.
    internal static Func<string?> VsWherePath = () => Supported
        ? $@"{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        : null;

    // parity-scaffolding: retain the real Executable by default, with an external process substitute for tests.
    internal static Func<string, IExecutable> CreateExecutable = path => new Executable(path);
}
