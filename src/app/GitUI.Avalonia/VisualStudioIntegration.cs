using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Avalonia.Controls.ApplicationLifetimes;
using EnvDTE;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Platform.Desktop;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;

namespace GitUI;

internal static class VisualStudioIntegration
{
    private const uint E_FAIL = 0x8000_4005;
    private const uint RPC_E_CALL_REJECTED = 0x8001_0001;

    static VisualStudioIntegration()
    {
        ThreadHelper.FileAndForget(async () =>
        {
            string? vswhere = VisualStudioDiscovery.VsWherePath();
            if (!File.Exists(vswhere))
            {
                return;
            }

            IExecutable executable = VisualStudioDiscovery.CreateExecutable(vswhere);
            ArgumentBuilder arguments =
            [
                "-prerelease", // Include prerelease versions of Visual Studio in the search.
                "-latest",
                "-requires Microsoft.VisualStudio.Product.Enterprise",
                "-requires Microsoft.VisualStudio.Product.Professional",
                "-requires Microsoft.VisualStudio.Product.Community",
                "-requiresAny",
                "-property productPath"
            ];
            _devEnvPath = await executable.GetOutputAsync(arguments);
        });
    }

    public static void Init()
    {
        // just create the static instance
    }

    [SupportedOSPlatform("windows")]
    public static void OpenFile(string filePath, int lineNumber = 0)
    {
        // Avalonia's desktop lifetime supplies the active form and its fallback owner.
        IClassicDesktopStyleApplicationLifetime desktop = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime
            ?? throw new InvalidOperationException("A desktop window is required to open Visual Studio.");
        Avalonia.Controls.Window form = desktop.Windows.FirstOrDefault(window => window.IsActive) ?? desktop.Windows.First();
        form.InvokeAndForget(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            bool firstAttempt = true;
            while (true)
            {
                try
                {
                    if (TryOpenFileInRunningInstance(filePath, lineNumber))
                    {
                        return;
                    }

                    break;
                }
                catch (COMException exception) when ((uint)exception.HResult == RPC_E_CALL_REJECTED)
                {
                    Trace.WriteLine(exception);

                    if (!firstAttempt && !MessageBoxes.ConfirmRetryOpenVisualStudio(form as GitExtensions.Shims.WinForms.IWin32Window))
                    {
                        return;
                    }

                    firstAttempt = false;
                }
            }

            if (_devEnvPath is not null)
            {
                using IProcess process = new Executable(_devEnvPath).Start(filePath);
            }
        });
    }

    [SupportedOSPlatform("windows")]
    private static bool TryOpenFileInRunningInstance(string filePath, int lineNumber = 0)
    {
        // When opening the context menu, we disable this item if the file does not exist.
        // So, we should not experience this situation in practice (barring some exotic race conditions).
        IEnumerable<DTE> instances = GetVisualStudioInstances();

        // Open the file
        Action<DTE> openFile = dte => dte.ExecuteCommand("File.OpenFile", filePath);
        Action<DTE>? goToLine = lineNumber > 0 ? dte => dte.ExecuteCommand("Edit.GoTo", lineNumber.ToString()) : null;

        // Bring the Visual Studio window to the front of the desktop
        Func<IntPtr, bool> setForegroundWindow = NativeMethods.SetForegroundWindow;
        return VisualStudioAutomation.TryOpenFileInRunningInstance(filePath, instances, openFile, goToLine, E_FAIL, setForegroundWindow);
    }

    public static bool IsVisualStudioInstalled => _devEnvPath is not null;

    private static string? _devEnvPath;

    [SupportedOSPlatform("windows")]
    private static IEnumerable<DTE> GetVisualStudioInstances()
    {
        // The DTE object must be retrieved from the main thread. Otherwise it denies to get DTE.MainWindow.HWnd sometimes.
        // Some ROT objects require elevated permissions.
        // Display name example: "!VisualStudio.DTE.16.0:73424"
        return VisualStudioAutomation.GetVisualStudioInstances(NativeMethods.GetRunningObjectTable, NativeMethods.CreateBindCtx);
    }

    [SupportedOSPlatform("windows")]
    private static class NativeMethods
    {
        public static bool SetForegroundWindow(IntPtr hwnd) => VisualStudioAutomation.SetForegroundWindow(hwnd);

        public static void CreateBindCtx(int reserved, out IBindCtx ppbc) => VisualStudioAutomation.CreateBindCtx(reserved, out ppbc);

        public static int GetRunningObjectTable(int reserved, out IRunningObjectTable prot)
            => VisualStudioAutomation.GetRunningObjectTable(reserved, out prot);
    }
}
