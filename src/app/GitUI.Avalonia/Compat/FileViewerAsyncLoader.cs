using System.Runtime.ExceptionServices;
using GitCommands;

namespace GitUI.Compat;

// The viewer's owner dispatcher can be joined by the synchronous dialog entry points.
internal sealed class FileViewerAsyncLoader(Func<Action, CancellationToken, Task> invokeOnOwnerMainThread) : IDisposable
{
    private readonly CancellationTokenSequence _cancellationSequence = new();

    public event EventHandler<AsyncErrorEventArgs>? LoadingError;

    public async Task LoadAsync(Func<Task> loadContent, CancellationToken cancellationToken)
    {
        try
        {
            await loadContent();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await invokeOnOwnerMainThread(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                AsyncErrorEventArgs args = new(exception) { Handled = LoadingError is not null };
                LoadingError?.Invoke(this, args);
                if (!args.Handled)
                {
                    ExceptionDispatchInfo.Capture(exception).Throw();
                }
            }, cancellationToken);
        }
    }

    public CancellationToken Next() => _cancellationSequence.Next();

    public void CancelCurrent() => _cancellationSequence.CancelCurrent();

    public void Dispose() => _cancellationSequence.Dispose();
}
