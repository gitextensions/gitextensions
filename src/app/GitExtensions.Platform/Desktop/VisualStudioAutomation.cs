using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using EnvDTE;
using GitUI;

namespace GitExtensions.Platform.Desktop;

[SupportedOSPlatform("windows")]
internal static class VisualStudioAutomation
{
    internal delegate int GetRunningObjectTableCallback(int reserved, out IRunningObjectTable table);

    internal delegate void CreateBindContextCallback(int reserved, out IBindCtx context);

    internal static bool TryOpenFileInRunningInstance(
        string filePath,
        IEnumerable<DTE> instances,
        Action<DTE> openFile,
        Action<DTE>? goToLine,
        uint noLineError,
        Func<IntPtr, bool> setForegroundWindow)
    {
        if (!File.Exists(filePath))
        {
            // When opening the context menu, we disable this item if the file does not exist.
            // So, we should not experience this situation in practice (barring some exotic race conditions).
            return false;
        }

        foreach (DTE dte in instances)
        {
            ProjectItem projectItem = dte.Solution.FindProjectItem(filePath);

            if (projectItem is not null)
            {
                // Open the file
                openFile(dte);
                if (goToLine is not null)
                {
                    try
                    {
                        goToLine(dte);
                    }
                    catch (COMException exception) when ((uint)exception.HResult == noLineError)
                    {
                        Debug.WriteLine(exception);
                    }
                }

                // Bring the Visual Studio window to the front of the desktop
                setForegroundWindow(dte.MainWindow.HWnd);

                return true;
            }
        }

        return false;
    }

    internal static IEnumerable<DTE> GetVisualStudioInstances(
        GetRunningObjectTableCallback getRunningObjectTable, CreateBindContextCallback createBindContext)
    {
        // The DTE object must be retrieved from the main thread. Otherwise it denies to get DTE.MainWindow.HWnd sometimes.
        ThreadHelper.ThrowIfNotOnUIThread();

        int retVal = getRunningObjectTable(0, out IRunningObjectTable rot);

        if (retVal != 0)
        {
            yield break;
        }

        rot.EnumRunning(out IEnumMoniker enumMoniker);

        const int count = 1;

        IMoniker[] moniker = new IMoniker[count];

        while (enumMoniker.Next(count, moniker, pceltFetched: IntPtr.Zero) == 0)
        {
            createBindContext(reserved: 0, out IBindCtx bindCtx);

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

    internal static bool SetForegroundWindow(IntPtr hwnd) => NativeMethods.SetForegroundWindow(hwnd);

    internal static void CreateBindCtx(int reserved, out IBindCtx ppbc) => NativeMethods.CreateBindCtx(reserved, out ppbc);

    internal static int GetRunningObjectTable(int reserved, out IRunningObjectTable prot)
        => NativeMethods.GetRunningObjectTable(reserved, out prot);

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
