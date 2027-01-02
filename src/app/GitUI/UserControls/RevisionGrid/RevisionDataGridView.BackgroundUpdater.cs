namespace GitUI.UserControls.RevisionGrid;

public sealed partial class RevisionDataGridView
{
    /// <summary>
    /// Coordinates background update executions. Requested reruns only "queue up" upto one.
    /// </summary>
    private sealed class BackgroundUpdater
    {
        private readonly Func<Task> _operation;
        private readonly int _cooldownMilliseconds;
        private readonly Lock _lock = new();
        private readonly TaskManager _taskManager;

        private volatile bool _executing;
        private volatile bool _rerunRequested;

        public BackgroundUpdater(TaskManager taskManager, Func<Task> operation, int cooldownMilliseconds)
        {
            _taskManager = taskManager ?? throw new ArgumentNullException(nameof(taskManager));
            _operation = operation ?? throw new ArgumentNullException(nameof(operation));
            _cooldownMilliseconds = cooldownMilliseconds;
        }

        public void ScheduleExecution()
        {
            lock (_lock)
            {
                if (_executing)
                {
                    // if currently running make sure it runs again
                    _rerunRequested = true;
                    return;
                }

                _executing = true;
            }

            // The operation can run inline and depend on the UI thread scheduling another update.
            _taskManager.FileAndForget(WrappedOperationAsync);
        }

        private async Task WrappedOperationAsync()
        {
            try
            {
                await _operation();
            }
            finally
            {
                await Task.Delay(_cooldownMilliseconds);

                bool rerun;
                lock (_lock)
                {
                    rerun = _rerunRequested;
                    _rerunRequested = false;
                    _executing = rerun;
                }

                if (rerun)
                {
                    _taskManager.FileAndForget(WrappedOperationAsync);
                }
            }
        }
    }
}
