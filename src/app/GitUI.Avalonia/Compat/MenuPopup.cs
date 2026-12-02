using Avalonia.Threading;

namespace GitUI.Compat;

internal static class MenuPopup
{
    internal static void InvokeAfterClose(Action close, Action command)
    {
        // Avalonia raises Click before the popup has finished dismissing.
        close();
        Dispatcher.UIThread.Post(command);
    }
}
