# Started on the Flatpak host. stdin is framed key input/resize, stdout is raw terminal output.
import collections
import contextlib
import errno
import fcntl
import os
import pty
import select
import shutil
import signal
import struct
import sys
import tempfile
import termios
import time


HEADER = struct.Struct("<i")
SIZE = struct.Struct("<HH")
MAX_FRAME = 65536


def resize(fd, rows, cols):
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))


def relay(master):
    os.set_blocking(master, False)
    os.set_blocking(0, False)
    os.set_blocking(1, False)
    received = bytearray()
    requests = collections.deque()
    output = memoryview(b"")
    master_open = True
    while master_open or output:
        while requests and isinstance(requests[0], tuple):
            resize(master, *requests.popleft())

        readers = [0] if not requests and master_open else []
        writers = []
        if master_open and not output:
            readers.append(master)
        if requests and master_open:
            writers.append(master)
        if output:
            writers.append(1)

        can_read, can_write, _ = select.select(readers, writers, [])
        if 0 in can_read:
            data = os.read(0, MAX_FRAME)
            if not data:
                return False
            received.extend(data)
            while len(received) >= HEADER.size:
                length, = HEADER.unpack_from(received)
                if length < 0 or length > MAX_FRAME:
                    raise ValueError("Invalid PTY relay input length")
                payload_size = length or SIZE.size
                end = HEADER.size + payload_size
                if len(received) < end:
                    break
                if length:
                    requests.append(memoryview(bytes(received[HEADER.size:end])))
                else:
                    requests.append(SIZE.unpack_from(received, HEADER.size))
                del received[:end]

        if master in can_read:
            try:
                output = memoryview(os.read(master, MAX_FRAME))
                master_open = bool(output)
            except OSError as error:
                if error.errno != errno.EIO:
                    raise
                master_open = False

        if master in can_write and master_open:
            try:
                current = requests.popleft()
                remaining = current[os.write(master, current):]
                if remaining:
                    requests.appendleft(remaining)
            except BlockingIOError:
                requests.appendleft(current)

        if 1 in can_write:
            output = output[os.write(1, output):]
    return True


def stop_shell(pid, master):
    foreground = 0
    with contextlib.suppress(OSError):
        foreground = os.tcgetpgrp(master)
    os.close(master)
    groups = {group for group in (pid, foreground) if group > 0}
    for group in groups:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(group, signal.SIGHUP)
        with contextlib.suppress(ProcessLookupError):
            os.killpg(group, signal.SIGCONT)

    deadline = time.monotonic() + 0.5
    while time.monotonic() < deadline:
        if os.waitpid(pid, os.WNOHANG)[0]:
            return
        time.sleep(0.01)

    for group in groups:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(group, signal.SIGKILL)
    os.waitpid(pid, 0)


def terminate(signum, _frame):
    raise SystemExit(128 + signum)


def main():
    cols, rows, selected, bash_startup, powershell_startup = sys.argv[1:]
    os.environ.update(TERM="xterm-256color", COLORTERM="truecolor")
    with tempfile.TemporaryDirectory(prefix="gitextensions-console-") as startup:
        executable = shutil.which(selected) if selected in ("powershell", "pwsh") else None
        if executable:
            kind, args = b"p", ["-NoLogo", "-NoExit", "-Command", powershell_startup]
        elif executable := shutil.which("bash"):
            filename = os.path.join(startup, "bashrc")
            with open(filename, "w", encoding="utf-8") as profile:
                profile.write(bash_startup)
            kind, args = b"b", ["--rcfile", filename, "-i"]
        else:
            executable = "/bin/sh"
            kind, args = b"s", ["-i"]
            os.environ["PS1"] = "\x1b]133;A\x07$PWD $ \x1b]133;B\x07"

        error_read, error_write = os.pipe2(os.O_CLOEXEC)
        pid, master = pty.fork()
        if pid == 0:
            os.close(error_read)
            try:
                resize(0, int(rows), int(cols))
                os.execve(executable, [executable, *args], os.environ)
            except OSError as error:
                os.write(error_write, str(error).encode("utf-8"))
            finally:
                os._exit(126)

        os.close(error_write)
        for signum in (signal.SIGHUP, signal.SIGTERM, signal.SIGINT):
            signal.signal(signum, terminate)
        reaped = False
        try:
            with os.fdopen(error_read, "rb") as startup_error:
                error = startup_error.read()
            if error:
                raise OSError(error.decode("utf-8"))
            os.write(1, b"GEPTY1" + kind)
            if not relay(master):
                return 0
            _, status = os.waitpid(pid, 0)
            reaped = True
            code = os.waitstatus_to_exitcode(status)
            return code if code >= 0 else 128 - code
        finally:
            if reaped:
                os.close(master)
            else:
                stop_shell(pid, master)


sys.exit(main())
