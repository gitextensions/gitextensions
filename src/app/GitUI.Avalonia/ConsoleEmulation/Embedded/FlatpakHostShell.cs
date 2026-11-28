using System.Buffers.Binary;
using System.Diagnostics;
using GitUI.Compat;
using Porta.Pty;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed class FlatpakHostShell(Action<ProcessStartInfo> forwardToHost)
{
    internal static FlatpakHostShell Default { get; } = new(FlatpakHost.ForwardToHost);

    internal async Task<(IPtyConnection Connection, string Shell)> SpawnAsync(
        string workDir, int cols, int rows, string selectedShell,
        Func<PtyOptions, CancellationToken, Task<IPtyConnection>> spawn, CancellationToken cancellationToken)
    {
        const string resourceName = "GitUI.ConsoleEmulation.Embedded.HostPtyRelay.py";
        using Stream script = typeof(FlatpakHostShell).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {resourceName}.");
        using StreamReader reader = new(script);
        ProcessStartInfo request = new("python3") { WorkingDirectory = workDir };
        request.ArgumentList.Add("-u");
        request.ArgumentList.Add("-c");
        request.ArgumentList.Add(await reader.ReadToEndAsync(cancellationToken));
        request.ArgumentList.Add(cols.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.ArgumentList.Add(rows.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.ArgumentList.Add(selectedShell);
        request.ArgumentList.Add(EmbeddedShell.BashStartup.ReplaceLineEndings("\n"));
        request.ArgumentList.Add(EmbeddedShell.PowerShellStartup.ReplaceLineEndings("\n"));
        forwardToHost(request);

        // The local PTY carries the Flatpak command's file descriptors in raw mode. The host relay
        // allocates the controlling TTY used by the shell and applies the requested dimensions there.
        PtyOptions options = new()
        {
            App = "/bin/sh",
            CommandLine = ["-c", "stty raw -echo || exit; exec \"$@\"", "gitextensions-host-pty", request.FileName, .. request.ArgumentList],
            Cols = cols,
            Rows = rows,
            Cwd = workDir,
            UseAsyncIo = true,
        };
        IPtyConnection connection = await spawn(options, cancellationToken);
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] response = new byte[7];
            await connection.ReaderStream.ReadExactlyAsync(response, timeout.Token);
            if (!response.AsSpan(0, 6).SequenceEqual("GEPTY1"u8))
            {
                throw new IOException("The Flatpak host did not start the terminal relay.");
            }

            string shell = response[6] switch
            {
                (byte)'b' => "bash",
                (byte)'p' => "powershell",
                (byte)'s' => "sh",
                _ => throw new IOException("The Flatpak host returned an unknown terminal shell."),
            };
            RelayInput input = new(connection.WriterStream);
            return (new ConsolePtyConnection(connection, input, input.Resize), shell);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            connection.Dispose();
            throw new TimeoutException("The Flatpak host did not answer the terminal relay request.", ex);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private sealed class RelayInput(Stream pipe) : Stream
    {
        private const int MaximumFrameLength = 65536;
        private readonly SemaphoreSlim _sendLock = new(1);

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => pipe.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Flush()
        {
            // A complete framed request flushes under the same lock as the write.
        }

        public override void Write(byte[] buffer, int offset, int count)
            => ThreadHelper.JoinableTaskFactory.Run(() => WriteAsync(buffer.AsMemory(offset, count)).AsTask());

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            for (int offset = 0; offset < buffer.Length; offset += MaximumFrameLength)
            {
                int length = Math.Min(MaximumFrameLength, buffer.Length - offset);
                byte[] frame = new byte[sizeof(int) + length];
                BinaryPrimitives.WriteInt32LittleEndian(frame, length);
                buffer.Slice(offset, length).CopyTo(frame.AsMemory(sizeof(int)));
                await SendAsync(frame, cancellationToken).ConfigureAwait(false);
            }
        }

        internal void Resize(int cols, int rows) => _ = ResizeAsync(cols, rows);

        private async Task ResizeAsync(int cols, int rows)
        {
            byte[] frame = new byte[sizeof(int) + (2 * sizeof(ushort))];
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(sizeof(int)), (ushort)rows);
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(sizeof(int) + sizeof(ushort)), (ushort)cols);
            try
            {
                await SendAsync(frame, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                Trace.TraceInformation("The host terminal closed before applying a resize.");
            }
        }

        private async Task SendAsync(byte[] frame, CancellationToken cancellationToken)
        {
            await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await pipe.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
                await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }
    }
}
