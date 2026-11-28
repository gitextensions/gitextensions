using Porta.Pty;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class ConsolePtyConnection(IPtyConnection connection, Stream? input = null, Action<int, int>? resize = null) : IPtyConnection
{
    // Both Porta backends close the output stream at exit. Let the view report exit after EOF so the
    // native process event cannot release the session before its final output has been rendered.
    public event EventHandler<PtyExitedEventArgs>? ProcessExited
    {
        add { }
        remove { }
    }

    public Stream ReaderStream => connection.ReaderStream;
    public Stream WriterStream => input ?? connection.WriterStream;
    public bool SupportsCancellableRead => connection.SupportsCancellableRead;
    public int Pid => connection.Pid;
    public int ExitCode => connection.ExitCode;
    public int ExitSignal => connection.ExitSignal;
    public bool HasExited => connection.HasExited;

    public bool WaitForExit(int milliseconds) => connection.WaitForExit(milliseconds);

    public void Kill() => connection.Kill();

    public Task KillAsync(bool entireProcessTree = true, TimeSpan? grace = null) => connection.KillAsync(entireProcessTree, grace);

    public void Resize(int cols, int rows)
    {
        if (resize is null)
        {
            connection.Resize(cols, rows);
        }
        else
        {
            resize(cols, rows);
        }
    }

    public void Dispose()
    {
        connection.Dispose();
        input?.Dispose();
    }
}
