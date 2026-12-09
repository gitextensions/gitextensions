using System.Diagnostics;
using Avalonia.Controls;
using GitExtensions.Platform;
using GitExtensions.Platform.Desktop;

namespace GitUI.Compat;

internal static class NativeApplicationChooser
{
    private const uint Execute = 0x00000004;
    private const int Cancelled = unchecked((int)0x800704C7);
    private const int Aborted = unchecked((int)0x80004004);

    // parity-scaffolding: replace only the external shell dialog in headless tests.
    private static Func<nint, string, uint, int> _showWindowsDialog = DesktopApplications.ShowWindowsDialog;

    // parity-scaffolding: replace only the external application launch in headless tests.
    private static Func<ProcessStartInfo, Task<bool>> _startApplication = DesktopApplications.StartApplicationAsync;

    internal static Task<bool> OpenAsync(TopLevel owner, string target)
        => AppPlatform.IsWindows
            ? Task.FromResult(OpenOnWindows(owner, target))
            : AppPlatform.IsMacOS
                ? OpenOnMacOSAsync(owner, target)
                : Task.FromResult(false);

    internal static bool OpenOnWindows(TopLevel owner, string target)
    {
        try
        {
            string fileName = Path.GetFullPath(target);
            using ModalDialog? modal = ModalDialog.ForPicker(owner);
            int result = _showWindowsDialog(owner.TryGetPlatformHandle()?.Handle ?? 0, fileName, Execute);
            return result >= 0 || result is Cancelled or Aborted;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static async Task<bool> OpenOnMacOSAsync(TopLevel owner, string target)
    {
        try
        {
            string fileName = Path.GetFullPath(target);
            string? application = await NativePicker.OpenApplicationPickerAsync(owner);
            if (application is null)
            {
                return true;
            }

            return await DesktopApplications.OpenOnMacOSAsync(application, fileName, _startApplication);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // parity-scaffolding: expose only external OS calls, preserving the production chooser wiring.
    internal static class TestAccessor
    {
        public static Func<nint, string, uint, int> ShowWindowsDialog
        {
            get => _showWindowsDialog;
            set => _showWindowsDialog = value;
        }

        public static Func<ProcessStartInfo, Task<bool>> StartApplication
        {
            get => _startApplication;
            set => _startApplication = value;
        }
    }
}
