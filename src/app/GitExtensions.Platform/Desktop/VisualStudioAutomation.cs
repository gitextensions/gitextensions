using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using EnvDTE;

namespace GitUI;

[SupportedOSPlatform("windows")]
internal static class VisualStudioAutomation
{
    private const uint E_FAIL = 0x8000_4005;

    internal static bool TryOpenFileInRunningInstance(string filePath, int lineNumber = 0)
    {
        if (!File.Exists(filePath))
        {
            // When opening the context menu, we disable this item if the file does not exist.
            // So, we should not experience this situation in practice (barring some exotic race conditions).
            return false;
        }

        foreach (DTE dte in GetVisualStudioInstances())
        {
            ProjectItem projectItem = dte.Solution.FindProjectItem(filePath);

            if (projectItem is not null)
            {
                // Open the file
                dte.ExecuteCommand("File.OpenFile", filePath);
                if (lineNumber > 0)
                {
                    try
                    {
                        dte.ExecuteCommand("Edit.GoTo", lineNumber.ToString());
                    }
                    catch (COMException exception) when ((uint)exception.HResult == E_FAIL)
                    {
                        Debug.WriteLine(exception);
                    }
                }

                // Bring the Visual Studio window to the front of the desktop
                NativeMethods.SetForegroundWindow(dte.MainWindow.HWnd);

                return true;
            }
        }

        return false;
    }

    private static IEnumerable<DTE> GetVisualStudioInstances()
    {
        // The DTE object must be retrieved from the main thread. Otherwise it denies to get DTE.MainWindow.HWnd sometimes.
        ThreadHelper.ThrowIfNotOnUIThread();

        int retVal = NativeMethods.GetRunningObjectTable(0, out IRunningObjectTable rot);

        if (retVal != 0)
        {
            yield break;
        }

        rot.EnumRunning(out IEnumMoniker enumMoniker);

        const int count = 1;

        IMoniker[] moniker = new IMoniker[count];

        while (enumMoniker.Next(count, moniker, pceltFetched: IntPtr.Zero) == 0)
        {
            NativeMethods.CreateBindCtx(reserved: 0, out IBindCtx bindCtx);

            string? displayName = null;

            try
            {
                moniker[0].GetDisplayName(bindCtx, pmkToLeft: null, out displayName);
            }
            catch (UnauthorizedAccessException)
            {
                // Some ROT objects require elevated permissions.
            }

            // Display name example: "!VisualStudio.DTE.16.0:73424"
            if (displayName?.StartsWith("!VisualStudio") == true)
            {
                rot.GetObject(moniker[0], out object obj);

                if (obj is DTE dte)
                {
                    yield return dte;
                }
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("ole32.dll")]
        public static extern void CreateBindCtx(int reserved, out IBindCtx ppbc);

        [DllImport("ole32.dll")]
        public static extern int GetRunningObjectTable(int reserved, out IRunningObjectTable prot);
    }
}
