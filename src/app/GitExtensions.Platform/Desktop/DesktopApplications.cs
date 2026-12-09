using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GitExtensions.Platform.Desktop;

internal static partial class DesktopApplications
{
    internal static Task<bool> OpenOnMacOSAsync(string application, string fileName, Func<ProcessStartInfo, Task<bool>> startApplication)
    {
        if (!Directory.Exists(application)
            || !string.Equals(Path.GetExtension(application), ".app", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(false);
        }

        ProcessStartInfo startInfo = new("/usr/bin/open") { UseShellExecute = false };
        startInfo.ArgumentList.Add("-a");
        startInfo.ArgumentList.Add(application);
        startInfo.ArgumentList.Add(fileName);
        return startApplication(startInfo);
    }

    internal static int ShowWindowsDialog(nint owner, string target, uint flags)
    {
        nint fileName = Marshal.StringToCoTaskMemUni(target);
        try
        {
            OpenAsInfo info = new() { FileName = fileName, ClassName = 0, Flags = flags };
            return SHOpenWithDialog(owner, in info);
        }
        finally
        {
            Marshal.FreeCoTaskMem(fileName);
        }
    }

    internal static async Task<bool> StartApplicationAsync(ProcessStartInfo startInfo)
    {
        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHOpenWithDialog")]
    private static partial int SHOpenWithDialog(nint owner, in OpenAsInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAsInfo
    {
        public nint FileName;
        public nint ClassName;
        public uint Flags;
    }
}
