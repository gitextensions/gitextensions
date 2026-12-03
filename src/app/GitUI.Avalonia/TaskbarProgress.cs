using GitUI.Compat;

namespace GitUI;

public static class TaskbarProgress
{
    private static void Try(Action<TaskbarManager> action)
    {
        const int TaskbarNotImplemented = unchecked((int)0x80004001);

        // Cross-platform constraint: the taskbar shell also carries the macOS Dock, so it decides the main-window check.
        if (TaskbarManager.RunningWithMainWindow && TaskbarManager.IsPlatformSupported)
        {
            try
            {
                action(TaskbarManager.Instance);
            }
            catch (InvalidOperationException)
            {
            }
            catch (ShellException ex) when (ex.HResult == TaskbarNotImplemented)
            {
                // Windows returns E_NOTIMPL when the desktop has no taskbar.
            }
        }
    }

    public static void Clear()
    {
        Try(taskbar => taskbar.SetProgressState(TaskbarProgressBarState.NoProgress));
    }

    public static void SetProgress(TaskbarProgressBarState state, int progressValue, int maximumValue)
    {
        Try(taskbar =>
        {
            taskbar.SetProgressState(state);
            taskbar.SetProgressValue(progressValue, maximumValue);
        });
    }

    public static void SetState(TaskbarProgressBarState state)
    {
        Try(taskbar => taskbar.SetProgressState(state));
    }
}
