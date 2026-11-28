using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Porta.Pty;
using Tmds.DBus.Protocol;

namespace GitUI.ConsoleEmulation.Embedded;

internal sealed partial class FlatpakHostShell(
    Func<PtyOptions, SafeFileHandle?, CancellationToken, Task<IPtyConnection>> spawn)
{
    private const string FileNotFound = "org.freedesktop.DBus.Error.FileNotFound";

    internal static FlatpakHostShell Default { get; } = new(FlatpakHostCommand.SpawnAsync);

    internal async Task<(IPtyConnection Connection, string Shell)> SpawnAsync(
        string workDir, int cols, int rows, string selectedShell, CancellationToken cancellationToken)
    {
        PtyOptions options = new()
        {
            Cwd = workDir,
            Cols = cols,
            Rows = rows,
            UseAsyncIo = true,
            Environment = new Dictionary<string, string>
            {
                ["TERM"] = "xterm-256color",
                ["COLORTERM"] = "truecolor",
            },
        };

        try
        {
            if (selectedShell is "powershell" or "pwsh")
            {
                options.App = selectedShell;
                options.CommandLine = ["-NoLogo", "-NoExit", "-Command", EmbeddedShell.PowerShellStartup.ReplaceLineEndings("\n")];
                try
                {
                    return (await spawn(options, null, cancellationToken), "powershell");
                }
                catch (DBusErrorReplyException ex) when (ex.ErrorName == FileNotFound)
                {
                    // Try the same Bash fallback as the sandbox shell.
                }
            }

            options.App = "bash";
            options.CommandLine = ["--rcfile", "/proc/self/fd/3", "-i"];
            using (SafeFileHandle startup = CreateBashStartup())
            {
                try
                {
                    return (await spawn(options, startup, cancellationToken), "bash");
                }
                catch (DBusErrorReplyException ex) when (ex.ErrorName == FileNotFound)
                {
                    // The POSIX shell still has prompt and directory integration.
                }
            }

            options.App = "/bin/sh";
            options.CommandLine = ["-i"];
            options.Environment["PS1"] = "\u001b]133;A\a$PWD $ \u001b]133;B\a";
            return (await spawn(options, null, cancellationToken), "sh");
        }
        catch (DBusExceptionBase ex)
        {
            throw new IOException("The Flatpak host service could not start the shell.", ex);
        }
    }

    private static SafeFileHandle CreateBashStartup()
    {
        // The file descriptor is readable on the host even when the sandbox's /tmp is private.
        const int closeOnExec = 1;
        int descriptor = CreateMemoryFile("gitextensions-bashrc", closeOnExec);
        if (descriptor < 0)
        {
            throw new IOException("Unable to create the Bash startup file.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }

        SafeFileHandle handle = new(descriptor, ownsHandle: true);
        try
        {
            RandomAccess.Write(handle, Encoding.UTF8.GetBytes(EmbeddedShell.BashStartup.ReplaceLineEndings("\n")), fileOffset: 0);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [LibraryImport("libc", EntryPoint = "memfd_create", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int CreateMemoryFile(string name, int flags);
}
