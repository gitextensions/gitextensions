namespace GitExtensions.Platform.Desktop;

internal sealed class LinuxLauncherEntry(string desktopId, Action<string, LauncherEntryUpdate> send)
{
    private readonly object _gate = new();
    private TaskbarProgressBarState _progressState;
    private double _progress;
    private bool _urgent;
    private LauncherEntryUpdate? _sent;

    internal void SetProgressState(TaskbarProgressBarState state)
    {
        lock (_gate)
        {
            _progressState = state;
            if (state == TaskbarProgressBarState.NoProgress)
            {
                _progress = 0;
            }

            SendUpdate();
        }
    }

    internal void SetProgressValue(ulong completed, ulong total)
    {
        lock (_gate)
        {
            // Like the Windows taskbar, a value shows a normal bar unless an error or paused state is set.
            if (_progressState is not (TaskbarProgressBarState.Error or TaskbarProgressBarState.Paused))
            {
                _progressState = TaskbarProgressBarState.Normal;
            }

            _progress = total == 0 ? 0 : Math.Clamp((double)completed / total, 0, 1);
            SendUpdate();
        }
    }

    internal void SetUrgency(bool urgent)
    {
        lock (_gate)
        {
            _urgent = urgent;
            SendUpdate();
        }
    }

    private void SendUpdate()
    {
        LauncherEntryUpdate update = new(
            _progress,
            ProgressVisible: _progressState is TaskbarProgressBarState.Normal or TaskbarProgressBarState.Error or TaskbarProgressBarState.Paused,
            _urgent);
        if (_sent == update)
        {
            return;
        }

        _sent = update;
        send($"application://{desktopId}.desktop", update);
    }
}
