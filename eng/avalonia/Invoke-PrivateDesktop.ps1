# parity-scaffolding: runs native smoke commands without switching the interactive desktop.
param(
    [Parameter(Mandatory)]
    [scriptblock]$Command,

    [ValidateRange(1, 14400)]
    [int]$TimeoutSeconds = 180,

    [string]$WorkingDirectory = (Get-Location).ProviderPath
)

$ErrorActionPreference = 'Stop'
if (-not ('GitExtensionsPrivateDesktop' -as [type]))
{
Add-Type -TypeDefinition @"
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
public static class GitExtensionsPrivateDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size;
        public string Reserved;
        public string Desktop;
        public string Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize;
        public IntPtr ReservedBytes, In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint Id, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public BasicJobLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);

    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref Startup startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint time);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint status);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, ref JobLimits information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    public static uint Run(string exe, string command, string directory, uint timeout)
    {
        string name = "GitExtensionsTest" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        IntPtr job = IntPtr.Zero;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            JobLimits limits = new() { Basic = new BasicJobLimits { Flags = 0x2000 } };
            if (job == IntPtr.Zero || !SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>())) throw new Win32Exception();
            Startup startup = new() { Size = Marshal.SizeOf<Startup>(), Desktop = "WinSta0\\" + name };
            if (!CreateProcess(exe, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero,
                false, 0x08000004, IntPtr.Zero, directory, ref startup, out ProcessInfo child)) throw new Win32Exception();
            try
            {
                if (!AssignProcessToJobObject(job, child.Process) || ResumeThread(child.Thread) == uint.MaxValue)
                {
                    int error = Marshal.GetLastWin32Error();
                    TerminateProcess(child.Process, 1);
                    throw new Win32Exception(error);
                }
                if (WaitForSingleObject(child.Process, timeout) != 0) throw new TimeoutException("The private desktop process did not exit before its timeout.");
                if (!GetExitCodeProcess(child.Process, out uint status)) throw new Win32Exception();
                return status;
            }
            finally
            {
                CloseHandle(child.Thread);
                CloseHandle(child.Process);
            }
        }
        finally
        {
            if (job != IntPtr.Zero) CloseHandle(job);
            CloseDesktop(desktop);
        }
    }
}
"@
}

$exe = (Get-Command pwsh).Source
$body = '$ErrorActionPreference = "Stop"; ' + $Command.ToString()
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body))
$arguments = '"{0}" -NoProfile -NonInteractive -STA -EncodedCommand {1}' -f $exe, $encoded
[GitExtensionsPrivateDesktop]::Run($exe, $arguments, $WorkingDirectory, $TimeoutSeconds * 1000)
