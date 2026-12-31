using Avalonia.Controls;
using GitExtensions.Platform;

namespace GitUI.Compat;

internal static class WindowActivationService
{
    internal static Action<Window> Activate { get; private set; } = NoActivation;

    internal static void Install() => Activate = AppPlatform.IsWindows ? ActivateOnWindows : NoActivation;

    private static void ActivateOnWindows(Window window)
    {
        // Explorer can lose foreground permission while the app loads. Avalonia's Show and
        // Activate both rely on SetForegroundWindow, which can leave Browse behind another app.
        if (window is { ShowActivated: true, IsVisible: true, Topmost: false, WindowState: not WindowState.Minimized }
            && ApplicationForms.ActiveForm is null)
        {
            window.ForceActivate();
        }
    }

    private static void NoActivation(Window window)
    {
    }
}
