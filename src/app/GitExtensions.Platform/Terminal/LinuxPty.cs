using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GitExtensions.Platform.Terminal;

// Porta.Pty 2.2.4 opens a PTY and forks its child in one operation. Flatpak starts
// its own process, so it needs a Linux pair whose slave has no controlling session yet.
internal sealed partial class LinuxPty(SafeFileHandle master, SafeFileHandle slave) : Stream
{
    private const int OpenReadWrite = 2;
    private const int OpenNoControllingTerminal = 0x100;
    private const int OpenNonBlocking = 0x800;
    private const int OpenCloseOnExec = 0x80000;
    private const uint GetSlave = 0x5441;
    private const uint SetWindowSize = 0x5414;
    private const int Interrupted = 4;
    private const int IoError = 5;
    private const int WouldBlock = 11;
    private const short PollRead = 1;
    private const short PollWrite = 4;

    internal SafeFileHandle Slave { get; } = slave;

    public override bool CanRead => !master.IsClosed;
    public override bool CanSeek => false;
    public override bool CanWrite => !master.IsClosed;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    internal static LinuxPty Open(int cols, int rows)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException();
        }

        const int flags = OpenReadWrite | OpenNoControllingTerminal | OpenCloseOnExec;
        SafeFileHandle master = OpenHandle(OpenMaster(flags | OpenNonBlocking), "open the PTY master");
        SafeFileHandle? slave = null;
        try
        {
            if (GrantSlave(master) < 0 || UnlockSlave(master) < 0)
            {
                throw GetError("prepare the PTY slave");
            }

            slave = OpenHandle(OpenSlave(master, GetSlave, flags), "open the PTY slave");
            LinuxPty terminal = new(master, slave);
            terminal.Resize(cols, rows);
            return terminal;
        }
        catch
        {
            slave?.Dispose();
            master.Dispose();
            throw;
        }
    }

    internal void Resize(int cols, int rows)
    {
        if (master.IsClosed)
        {
            return;
        }

        WindowSize size = new() { Rows = checked((ushort)rows), Cols = checked((ushort)cols) };
        if (SetSize(master, SetWindowSize, ref size) < 0)
        {
            throw GetError("resize the PTY");
        }
    }

    public override void Flush()
    {
        // Every write goes to the device immediately.
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override unsafe int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
        {
            return 0;
        }

        try
        {
            while (!master.IsClosed)
            {
                fixed (byte* address = buffer)
                {
                    nint count = ReadMaster(master, address, (nuint)buffer.Length);
                    if (count >= 0)
                    {
                        return (int)count;
                    }
                }

                switch (Marshal.GetLastPInvokeError())
                {
                    case IoError:
                        // Linux reports EIO after the last slave descriptor closes.
                        return 0;
                    case Interrupted:
                        continue;
                    case WouldBlock:
                        WaitForIo(PollRead);
                        break;
                    default:
                        throw GetError("read the PTY");
                }
            }
        }
        catch (ObjectDisposedException) when (master.IsClosed)
        {
            // Closing can release the descriptor between polling and reading.
        }

        return 0;
    }

    public override void Write(byte[] buffer, int offset, int count)
        => Write(buffer.AsSpan(offset, count), CancellationToken.None);

    public override void Write(ReadOnlySpan<byte> buffer) => Write(buffer, CancellationToken.None);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        => new(Task.Run(() => Write(buffer.Span, cancellationToken), cancellationToken));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Slave.Dispose();
            master.Dispose();
        }

        base.Dispose(disposing);
    }

    private unsafe void Write(ReadOnlySpan<byte> buffer, CancellationToken cancellationToken)
    {
        while (!buffer.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fixed (byte* address = buffer)
            {
                nint count = WriteMaster(master, address, (nuint)buffer.Length);
                if (count > 0)
                {
                    buffer = buffer[(int)count..];
                    continue;
                }
            }

            switch (Marshal.GetLastPInvokeError())
            {
                case Interrupted:
                    continue;
                case WouldBlock:
                    WaitForIo(PollWrite);
                    break;
                default:
                    throw GetError("write the PTY");
            }
        }
    }

    private void WaitForIo(short events)
    {
        // Bound each borrow of the master FD so disposing it can hang up an idle terminal.
        bool addRef = false;
        try
        {
            master.DangerousAddRef(ref addRef);
            PollDescriptor descriptor = new() { FileDescriptor = master.DangerousGetHandle().ToInt32(), Events = events };
            if (Poll(ref descriptor, 1, 100) < 0 && Marshal.GetLastPInvokeError() != Interrupted)
            {
                throw GetError("poll the PTY");
            }
        }
        finally
        {
            if (addRef)
            {
                master.DangerousRelease();
            }
        }
    }

    private static SafeFileHandle OpenHandle(int descriptor, string action)
        => descriptor >= 0 ? new SafeFileHandle(descriptor, ownsHandle: true) : throw GetError(action);

    private static IOException GetError(string action)
        => new($"Unable to {action}.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowSize
    {
        internal ushort Rows;
        internal ushort Cols;
        internal ushort Width;
        internal ushort Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollDescriptor
    {
        internal int FileDescriptor;
        internal short Events;
        internal short ReturnedEvents;
    }

    [LibraryImport("libc", EntryPoint = "posix_openpt", SetLastError = true)]
    private static partial int OpenMaster(int flags);

    [LibraryImport("libc", EntryPoint = "grantpt", SetLastError = true)]
    private static partial int GrantSlave(SafeFileHandle master);

    [LibraryImport("libc", EntryPoint = "unlockpt", SetLastError = true)]
    private static partial int UnlockSlave(SafeFileHandle master);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int OpenSlave(SafeFileHandle master, nuint request, int flags);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int SetSize(SafeFileHandle master, nuint request, ref WindowSize size);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    private static unsafe partial nint ReadMaster(SafeFileHandle master, byte* buffer, nuint count);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static unsafe partial nint WriteMaster(SafeFileHandle master, byte* buffer, nuint count);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(ref PollDescriptor descriptor, nuint count, int milliseconds);
}
