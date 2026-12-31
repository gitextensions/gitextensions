using System.Diagnostics;
using System.Text;
using GitCommands.Logging;
using GitExtensions.Extensibility;
using GitUI;
using Microsoft.VisualStudio.Threading;

namespace GitCommands;

/// <summary>
///  Wraps an executable file and provides process creation with logging and environment setup.
/// </summary>
public sealed class Executable : IExecutable
{
    private readonly string _workingDir;
    private readonly Func<string> _fileNameProvider;

    /// <summary>
    ///  Initializes a new instance of the <see cref="Executable"/> class with a fixed file name.
    /// </summary>
    /// <param name="fileName">The path to the executable file.</param>
    /// <param name="workingDir">The working directory in which the process will be started.</param>
    public Executable(string fileName, string workingDir = "")
        : this(() => fileName, workingDir)
    {
    }

    /// <summary>
    ///  Initializes a new instance of the <see cref="Executable"/> class with a deferred file name resolution.
    /// </summary>
    /// <param name="fileNameProvider">A delegate that returns the path to the executable file.</param>
    /// <param name="workingDir">The working directory in which the process will be started.</param>
    /// <param name="prefixArguments">Arguments that are prepended to every invocation.</param>
    public Executable(Func<string> fileNameProvider, string workingDir = "", string prefixArguments = "")
    {
        _workingDir = workingDir;
        _fileNameProvider = fileNameProvider;
        PrefixArguments = prefixArguments;
    }

    public string WorkingDir => _workingDir;

    public string Command => _fileNameProvider();

    public string PrefixArguments { get; }

    public IProcess Start(ArgumentString arguments = default,
                          bool createWindow = false,
                          bool redirectInput = false,
                          bool redirectOutput = false,
                          Encoding? outputEncoding = null,
                          bool useShellExecute = false,
                          bool throwOnErrorExit = true,
                          CancellationToken cancellationToken = default)
    {
        // TODO should we set these on the child process only?
        EnvironmentConfiguration.SetEnvironmentVariables();

        string args = (arguments.Arguments ?? "").Replace("$QUOTE$", "\\\"");

        string fileName = _fileNameProvider();

        return new ProcessWrapper(fileName, PrefixArguments, args, _workingDir, createWindow, redirectInput, redirectOutput, outputEncoding, useShellExecute, throwOnErrorExit, cancellationToken);
    }

    #region ProcessWrapper

    /// <summary>
    /// Manages the lifetime of a process. The <see cref="Process"/> object has many members
    /// that throw at different times in the lifecycle of the process, such as after it is disposed. This class
    /// provides a simplified API that meets the need of this application via the <see cref="IProcess"/> interface.
    /// </summary>
    private sealed class ProcessWrapper : IProcess
    {
        // TODO should this use TaskCreationOptions.RunContinuationsAsynchronously
        private readonly TaskCompletionSource<int> _exitTaskCompletionSource = new();

        private readonly CancellationToken _cancellationToken;
        private readonly Encoding? _errorEncoding;
        private readonly MemoryStream? _errorOutputStream;
        private readonly ProcessOperation _logOperation;
        private readonly Task _outputErrDrainTask = Task.CompletedTask;
        private readonly Task _outputStdDrainTask = Task.CompletedTask;
        private readonly TimeSpan _outDrainTimeout = TimeSpan.FromMilliseconds(500);
        private readonly Process _process;
        private readonly bool _redirectInput;
        private readonly bool _redirectOutput;
        private readonly Lock _lock = new();
        private readonly bool _throwOnErrorExit;

        private bool _disposed;
        private bool _exitHandlerRemoved;
        private string? _errorOutput;
        private Task? _processExitTask;

        public ProcessWrapper(string fileName,
                              string prefixArguments,
                              string arguments,
                              string workDir,
                              bool createWindow,
                              bool redirectInput,
                              bool redirectOutput,
                              Encoding? outputEncoding,
                              bool useShellExecute,
                              bool throwOnErrorExit,
                              CancellationToken cancellationToken)
        {
            // since Git 2.56 the command may fail without output redirection
            bool forceRedirect = !redirectOutput && !createWindow && !useShellExecute;
            if (forceRedirect)
            {
                Trace.WriteLine($"ProcessWrapper: Redirecting output to null stream for {fileName} {prefixArguments} {arguments}");
                redirectOutput = true;
                outputEncoding ??= Encoding.Default;
            }

            DebugHelpers.Assert(redirectOutput == (outputEncoding is not null), "redirectOutput == (outputEncoding is not null)");
            _redirectInput = redirectInput;
            _redirectOutput = redirectOutput;
            _throwOnErrorExit = throwOnErrorExit;
            _cancellationToken = cancellationToken;

            _errorEncoding = outputEncoding;
            if (throwOnErrorExit)
            {
                _errorEncoding ??= Encoding.Default;
            }

            if (throwOnErrorExit || redirectOutput)
            {
                _errorOutputStream = new MemoryStream();
            }

            _process = new Process
            {
                EnableRaisingEvents = true,
                StartInfo =
                {
                    UseShellExecute = useShellExecute,
                    Verb = useShellExecute ? "open" : string.Empty,
                    ErrorDialog = false,
                    CreateNoWindow = !createWindow,
                    RedirectStandardInput = redirectInput,
                    RedirectStandardOutput = redirectOutput,
                    RedirectStandardError = _errorOutputStream is not null,
                    StandardOutputEncoding = outputEncoding,
                    StandardErrorEncoding = _errorEncoding,
                    FileName = fileName,
                    Arguments = $"{prefixArguments}{arguments}",
                    WorkingDirectory = workDir
                }
            };

            _logOperation = CommandLog.LogProcessStart($"{fileName} {prefixArguments}".Trim(), arguments, workDir);

            try
            {
                try
                {
                    if (!_process.Start())
                    {
                        // Shell dispatch can succeed without creating an associated process.
                        _exitHandlerRemoved = true;
                        _logOperation.LogProcessEnd(exitCode: 0);
                        _exitTaskCompletionSource.TrySetResult(0);
                        Dispose();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _exitHandlerRemoved = true;
                    _exitTaskCompletionSource.TrySetException(ex);

                    // Construction failed, so no caller receives this private exit task.
                    // Observe its fault before rethrowing the same startup exception.
                    _ = _exitTaskCompletionSource.Task.Exception;
                    throw;
                }

                try
                {
                    _logOperation.SetProcessId(_process.Id);
                }
                catch (InvalidOperationException ex) when (useShellExecute)
                {
                    // _process.Start() has succeeded, ignore the failure getting the _process.Id
                    _logOperation.LogProcessEnd(ex);
                }

                if (_errorOutputStream is not null)
                {
                    _outputErrDrainTask = _process.StandardError.BaseStream.CopyToAsync(_errorOutputStream, cancellationToken);
                }

                if (forceRedirect)
                {
                    _outputStdDrainTask = _process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
                }

                // Exit handling must not observe the drain tasks before they are initialized.
                _process.Exited += OnProcessExit;
                if (_process.HasExited)
                {
                    OnProcessExit(_process, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                Dispose();

                _logOperation.LogProcessEnd(ex);
                throw new ExternalOperationException($"{fileName} {prefixArguments}".Trim(), arguments, workDir, innerException: ex);
            }
        }

        private async Task HandleProcessExitAsync()
        {
            try
            {
                int exitCode = _process.ExitCode;
                string fileName = _process.StartInfo.FileName;
                string arguments = _process.StartInfo.Arguments;
                string workingDirectory = _process.StartInfo.WorkingDirectory;

                // The process has exited, but the output streams may not have been fully drained yet.
                // Wait a short time, truncate rather than block indefinitely.
                await _outputErrDrainTask.WaitAsync(_outDrainTimeout, _cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
                string? errorOutput = ReadErrorOutput();
                _logOperation.LogProcessEnd(exitCode, errorOutput);

                if (_throwOnErrorExit && exitCode != 0)
                {
                    string errorMessage = errorOutput?.Length is > 0 ? errorOutput : "External program returned non-zero exit code.";
                    Exception ex
                        = new ExternalOperationException(command: fileName,
                                arguments,
                                workingDirectory,
                                exitCode,
                                new Exception(errorMessage));
                    if (exitCode == NativeMethods.STATUS_CONTROL_C_EXIT)
                    {
                        ex = new OperationCanceledException("Ctrl+C pressed or console closed", ex);
                    }

                    _exitTaskCompletionSource.TrySetException(ex);
                }

                _exitTaskCompletionSource.TrySetResult(exitCode);
            }
            catch (Exception ex)
            {
                _logOperation.LogProcessEnd(ex);
                _exitTaskCompletionSource.TrySetException(ex);
            }

            return;

            string? ReadErrorOutput()
            {
                if (_errorOutputStream is null || _errorEncoding is null)
                {
                    return null;
                }

                try
                {
                    _errorOutput = _errorEncoding.GetString(_errorOutputStream.GetBuffer(), 0, (int)_errorOutputStream.Length);

                    return _errorOutput.Trim();
                }
                catch (Exception ex)
                {
                    return $"Failed to read: {ex}";
                }
            }
        }

        private void OnProcessExit(object? sender, EventArgs eventArgs)
        {
            lock (_lock)
            {
                // The Exited event can be raised after the process is disposed, however
                // if the Process is disposed then reading ExitCode will throw.
                if (!_disposed && !_exitHandlerRemoved)
                {
                    _process.Exited -= OnProcessExit;
                    _exitHandlerRemoved = true;
                    _processExitTask = HandleProcessExitAsync();
                }
            }
        }

        public StreamWriter StandardInput
        {
            get
            {
                if (!_redirectInput)
                {
                    throw new InvalidOperationException("Process was not created with redirected input.");
                }

                return _process.StandardInput;
            }
        }

        public StreamReader StandardOutput
        {
            get
            {
                if (!_redirectOutput)
                {
                    throw new InvalidOperationException("Process was not created with redirected output.");
                }

                return _process.StandardOutput;
            }
        }

        public string StandardError
        {
            get
            {
                if (_errorOutput is null)
                {
                    throw new InvalidOperationException("Process was not created with redirected output.");
                }

                return _errorOutput;
            }
        }

        public void Kill(bool entireProcessTree) => _process.Kill(entireProcessTree);

        public void WaitForInputIdle() => _process.WaitForInputIdle();

#pragma warning disable VSTHRD003 // Avoid awaiting foreign Tasks
        public async Task<int> WaitForExitAsync()
        {
            int exitCode = await _exitTaskCompletionSource.Task.ConfigureAwait(continueOnCapturedContext: false);
            await Task.WhenAll(
                _outputStdDrainTask.WaitAsync(_outDrainTimeout, _cancellationToken),
                _outputErrDrainTask.WaitAsync(_outDrainTimeout, _cancellationToken))
                .ConfigureAwait(continueOnCapturedContext: false);
            return exitCode;
        }
#pragma warning restore VSTHRD003 // Avoid awaiting foreign Tasks

        public Task<int> WaitForExitAsync(CancellationToken token) => WaitForExitAsync().WithCancellation(token);

        public int WaitForExit() => ThreadHelper.JoinableTaskFactory.Run(WaitForExitAsync);

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                if (!_exitHandlerRemoved)
                {
                    // HandleProcessExitAsync directly, do not rely on event execution
                    _process.Exited -= OnProcessExit;
                    _exitHandlerRemoved = true;

                    try
                    {
                        if (_process.HasExited)
                        {
                            _processExitTask = HandleProcessExitAsync();
                        }
                        else if (_cancellationToken.IsCancellationRequested)
                        {
                            // Directly kill the process because Ctrl+C does not reach the git process how we start it
                            _process.Kill(entireProcessTree: true);

                            OperationCanceledException ex = new("Process killed");
                            _logOperation.LogProcessEnd(ex);
                            _exitTaskCompletionSource.TrySetException(ex);
                        }
                        else
                        {
                            _exitTaskCompletionSource.TrySetCanceled();
                        }
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine(ex);
                    }
                }
            }

            if (_processExitTask is null)
            {
                _process.Dispose();
            }

            _ = DisposeResourcesAsync();
        }

        private async Task DisposeResourcesAsync()
        {
            try
            {
                try
                {
                    await Task.WhenAll(_processExitTask ?? Task.CompletedTask,
                        _outputErrDrainTask.WaitAsync(_outDrainTimeout, _cancellationToken),
                        _outputStdDrainTask.WaitAsync(_outDrainTimeout, _cancellationToken))
                        .ConfigureAwait(continueOnCapturedContext: false);
                }
                catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
                {
                    // Cancellation also cancels the stream copies during process disposal.
                }
                catch (Exception ex)
                {
                    _logOperation.LogProcessEnd(ex);
                }
                finally
                {
                    _process.Dispose();
                    if (_errorOutputStream is not null)
                    {
                        await _errorOutputStream.DisposeAsync().ConfigureAwait(continueOnCapturedContext: false);
                    }

                    _logOperation.NotifyDisposed();
                }
            }
            catch
            {
                // give up
            }
        }
    }

    #endregion
}
