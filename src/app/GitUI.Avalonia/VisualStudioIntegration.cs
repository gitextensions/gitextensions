using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls.ApplicationLifetimes;
using GitCommands;
using GitExtensions.Extensibility;
using GitUI.Compat;
using Microsoft.VisualStudio.Threading;

namespace GitUI;

[SupportedOSPlatform("windows")]
internal static class VisualStudioIntegration
{
    private const uint RPC_E_CALL_REJECTED = 0x8001_0001;

    static VisualStudioIntegration()
    {
        ThreadHelper.FileAndForget(async () =>
        {
            string vswhere = VisualStudioDiscovery.VsWherePath();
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

    private static bool TryOpenFileInRunningInstance(string filePath, int lineNumber = 0)
        => VisualStudioAutomation.TryOpenFileInRunningInstance(filePath, lineNumber);

    public static bool IsVisualStudioInstalled => _devEnvPath is not null;

    private static string? _devEnvPath;
}
