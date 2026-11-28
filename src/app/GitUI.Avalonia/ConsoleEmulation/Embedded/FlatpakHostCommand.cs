using System.Diagnostics;
using System.Text;
using GitUI.Compat;
using Microsoft.Win32.SafeHandles;
using Porta.Pty;
using Tmds.DBus.Protocol;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class FlatpakHostCommand(
    LinuxPty terminal,
    DBusConnection connection,
    IDisposable observer,
    Task<(uint Pid, uint Status)?> exit,
    int pid) : IPtyConnection
{
    private const string Destination = "org.freedesktop.Flatpak";
    private const string Path = "/org/freedesktop/Flatpak/Development";
    private const string Interface = "org.freedesktop.Flatpak.Development";
    private const uint WatchBus = 2;
    private const uint SigKill = 9;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HangupGrace = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(1);
    private int _disposed;

    // The terminal reads the final bytes before reporting exit. It obtains the actual wait
    // status from HostCommandExited once the last slave descriptor closes.
    public event EventHandler<PtyExitedEventArgs>? ProcessExited
    {
        add { }
        remove { }
    }

    public Stream ReaderStream => terminal;
    public Stream WriterStream => terminal;
    public bool SupportsCancellableRead => false;
    public int Pid => pid;
    public bool HasExited => exit.IsCompletedSuccessfully;
    public int ExitCode
    {
        get
        {
            if (ExitStatus is not { } status)
            {
                return -1;
            }

            int signal = (int)(status & 0x7f);
            return signal == 0 ? (int)((status >> 8) & 0xff) : 128 + signal;
        }
    }

    public int ExitSignal => (int)(ExitStatus.GetValueOrDefault() & 0x7f);

    private uint? ExitStatus
    {
        get
        {
#pragma warning disable VSTHRD002 // A completed task is read without waiting.
            return exit.IsCompletedSuccessfully && exit.Result is { } value && value.Pid == Pid ? value.Status : null;
#pragma warning restore VSTHRD002
        }
    }

    internal static async Task<IPtyConnection> SpawnAsync(
        PtyOptions options, SafeFileHandle? startup, CancellationToken cancellationToken)
    {
        string address = DBusAddress.Session ?? throw new PlatformNotSupportedException("No D-Bus session address is available.");
        LinuxPty terminal = LinuxPty.Open(options.Cols, options.Rows);
        DBusConnection connection = new(new DBusConnectionOptions(address) { AutoConnect = false });
        IDisposable? observer = null;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StartupTimeout);
        try
        {
            await connection.ConnectAsync().AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
            TaskCompletionSource<(uint Pid, uint Status)?> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
            observer = await connection.AddMatchAsync(
                new MatchRule
                {
                    Type = MessageType.Signal,
                    Sender = Destination,
                    Path = Path,
                    Interface = Interface,
                    Member = "HostCommandExited",
                },
                static (message, _) =>
                {
                    Reader reader = message.GetBodyReader();
                    return (reader.ReadUInt32(), reader.ReadUInt32());
                },
                notification =>
                {
                    if (notification.HasValue)
                    {
                        exit.TrySetResult(notification.Value);
                    }
                    else
                    {
                        terminal.Dispose();
                        exit.TrySetResult(null);
                    }
                },
                emitOnCapturedContext: false,
                ObserverFlags.EmitOnConnectionClosed,
                state: null).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);

            uint hostPid = await connection.CallMethodAsync(
                CreateLaunchMessage(connection, options, terminal.Slave, startup),
                static (message, _) => message.GetBodyReader().ReadUInt32(),
                null).WaitAsync(timeout.Token).ConfigureAwait(false);
            terminal.Slave.Dispose();
            return new FlatpakHostCommand(terminal, connection, observer, exit.Task, checked((int)hostPid));
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            await terminal.DisposeAsync().ConfigureAwait(false);
            observer?.Dispose();
            connection.Dispose();
            throw new TimeoutException("The Flatpak host service did not start the terminal.", ex);
        }
        catch
        {
            await terminal.DisposeAsync().ConfigureAwait(false);
            observer?.Dispose();
            connection.Dispose();
            throw;
        }
    }

    public void Resize(int cols, int rows) => terminal.Resize(cols, rows);

    public bool WaitForExit(int milliseconds)
    {
#pragma warning disable VSTHRD002 // The Porta.Pty contract exposes a bounded synchronous wait.
        return exit.Wait(milliseconds);
#pragma warning restore VSTHRD002
    }

    public void Kill() => ThreadHelper.JoinableTaskFactory.Run(() => KillAsync());

    public async Task KillAsync(bool entireProcessTree = true, TimeSpan? grace = null)
    {
        await terminal.DisposeAsync().ConfigureAwait(false);
        try
        {
            // Closing the master first lets the kernel hang up the controlling terminal and
            // lets interactive shells notify their jobs. The bus signal is only the backstop.
            await exit.WaitAsync(grace ?? HangupGrace).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
        }

        try
        {
            MessageWriter writer = connection.GetMessageWriter();
            writer.WriteMethodCallHeader(Destination, Path, Interface, "HostCommandSignal", "uub");
            writer.WriteUInt32(checked((uint)Pid));
            writer.WriteUInt32(SigKill);
            writer.WriteBool(entireProcessTree);
            await connection.CallMethodAsync(writer.CreateMessage()).WaitAsync(SignalTimeout).ConfigureAwait(false);
            await exit.WaitAsync(SignalTimeout).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException)
        {
            Trace.TraceWarning(ex.ToString());
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Kill();
        }
        finally
        {
            observer.Dispose();
            connection.Dispose();
        }
    }

    private static MessageBuffer CreateLaunchMessage(
        DBusConnection connection, PtyOptions options, SafeFileHandle slave, SafeFileHandle? startup)
    {
        MessageWriter writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Destination, Path, Interface, "HostCommand", "ayaaya{uh}a{ss}u");
        writer.WriteArray(Encoding.UTF8.GetBytes(options.Cwd + '\0'));

        ArrayStart argv = writer.WriteArrayStart(DBusType.Array);
        writer.WriteArray(Encoding.UTF8.GetBytes(options.App + '\0'));
        foreach (string argument in options.CommandLine)
        {
            writer.WriteArray(Encoding.UTF8.GetBytes(argument + '\0'));
        }

        writer.WriteArrayEnd(argv);

        ArrayStart descriptors = writer.WriteDictionaryStart();
        for (uint descriptor = 0; descriptor <= 2; descriptor++)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteUInt32(descriptor);
            writer.WriteHandle(slave);
        }

        if (startup is not null)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteUInt32(3);
            writer.WriteHandle(startup);
        }

        writer.WriteDictionaryEnd(descriptors);
        ArrayStart environment = writer.WriteDictionaryStart();
        foreach ((string name, string value) in options.Environment)
        {
            writer.WriteDictionaryEntryStart();
            writer.WriteString(name);
            writer.WriteString(value);
        }

        writer.WriteDictionaryEnd(environment);
        writer.WriteUInt32(WatchBus);
        return writer.CreateMessage();
    }
}
