using System.ComponentModel;
using System.Diagnostics;
using GitExtensions.Platform.Distribution;

namespace GitExtensions.Platform.Host;

/// <summary>
///  The host environment inside a Flatpak sandbox: host programs start through <c>flatpak-spawn --host</c>, which needs
///  the <c>org.freedesktop.Flatpak</c> talk permission.
/// </summary>
/// <remarks>
///  Paths follow the package's <c>--filesystem=host</c> grant: host directories keep their paths inside the sandbox,
///  except the directories the sandbox replaces with its own (runtime, application, temporary and system directories).
/// </remarks>
public sealed class FlatpakHostEnvironment : IHostEnvironment
{
    internal const string SpawnPath = "/usr/bin/flatpak-spawn";

    private const int NotFoundExitCode = 44;

    // Directories whose sandbox contents differ from the host's. /var/home and /var/mnt are the host's homes and mounts
    // on ostree-based systems and are shared.
    private static readonly string[] _sandboxDirectories =
        ["/app", "/bin", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/proc", "/run", "/sbin", "/sys", "/tmp", "/usr", "/var"];
    private static readonly string[] _sharedVarDirectories = ["/var/home", "/var/mnt"];

    // The host's own system directories, which the sandbox sees under /run/host.
    private static readonly string[] _hostSystemDirectories = ["/usr", "/etc"];

    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly HostQuery _query;
    private readonly string _spawnPath;

    public FlatpakHostEnvironment()
        : this(Environment.GetEnvironmentVariable, HostProcess.QueryAsync, SpawnPath)
    {
    }

    internal FlatpakHostEnvironment(Func<string, string?> getEnvironmentVariable, HostQuery query, string spawnPath)
    {
        _getEnvironmentVariable = getEnvironmentVariable;
        _query = query;
        _spawnPath = spawnPath;
    }

    public HostBridge Bridge => HostBridge.FlatpakSpawn;

    public async Task<HostProgram?> LocateAsync(string name, IReadOnlyCollection<string>? flatpakAppIds = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        HostQueryResult result = await QueryHostAsync(
            ["-c", $"command -v \"$1\" || exit {NotFoundExitCode}", "gitextensions-tool-lookup", name],
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.Output))
        {
            return new HostProgram(result.Output.TrimEnd('\r', '\n'));
        }

        if (result.ExitCode != NotFoundExitCode)
        {
            throw Unavailable(result.Error);
        }

        if (flatpakAppIds is not { Count: > 0 })
        {
            return null;
        }

        result = await QueryHostAsync(
            ["-c", "flatpak=$(command -v flatpak) || exit 0; printf '%s\\0' \"$flatpak\"; \"$flatpak\" list --app --columns=application", "gitextensions-installed-host-apps"],
            cancellationToken).ConfigureAwait(false);
        string[] fields = result.Output.Split('\0', 2);
        if (result.ExitCode != 0 || fields.Length != 2 || !fields[0].StartsWith('/'))
        {
            if (result.ExitCode != 0)
            {
                Trace.TraceWarning($"Cannot list installed host Flatpak applications: {result.Error}");
            }

            return null;
        }

        HashSet<string> installed = HostProcess.ParseLines(fields[1]);
        string? appId = flatpakAppIds.FirstOrDefault(installed.Contains);
        return appId is null ? null : new HostProgram(fields[0], ["run", appId]);
    }

    public ProcessStartInfo CreateStartInfo(
        HostProgram program,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        ProcessStartInfo startInfo = new(_spawnPath) { UseShellExecute = false };
        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add("--watch-bus");
        if (workingDirectory is not null)
        {
            string hostDirectory = HostPath(workingDirectory)
                ?? throw new ArgumentException($"The host cannot see the directory {workingDirectory}.", nameof(workingDirectory));
            startInfo.ArgumentList.Add($"--directory={hostDirectory}");
        }

        if (environment is not null)
        {
            foreach ((string name, string value) in environment)
            {
                if (name.Length == 0 || name.Contains('='))
                {
                    throw new ArgumentException($"'{name}' is not an environment variable name.", nameof(environment));
                }

                startInfo.ArgumentList.Add($"--env={name}={value}");
            }
        }

        startInfo.ArgumentList.Add(program.Executable);
        foreach (string argument in program.PrefixArguments.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    public Process Launch(HostProgram program, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        ProcessStartInfo startInfo = CreateStartInfo(program, arguments, workingDirectory);
        try
        {
            return Process.Start(startInfo) ?? throw Unavailable("The host launcher could not start.");
        }
        catch (Win32Exception exception)
        {
            throw Unavailable(exception.Message, exception);
        }
    }

    public string? HostPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!path.StartsWith('/'))
        {
            throw new ArgumentException($"{path} is not an absolute path.", nameof(path));
        }

        string normalized = Normalize(path);
        foreach (string directory in _hostSystemDirectories)
        {
            if (IsWithin(normalized, "/run/host" + directory))
            {
                return normalized["/run/host".Length..];
            }
        }

        bool sandboxOnly = _sandboxDirectories.Any(directory => IsWithin(normalized, directory))
            && !_sharedVarDirectories.Any(directory => IsWithin(normalized, directory));
        return sandboxOnly ? null : normalized;
    }

    public string ShareFile(string path)
    {
        string? hostPath = HostPath(path);
        if (hostPath is not null)
        {
            return hostPath;
        }

        // Flatpak keeps the application's cache directory in the user's home, which the host sees at the same path.
        string? cache = _getEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrEmpty(cache) || !cache.StartsWith('/'))
        {
            throw Unavailable("The application cache directory is unavailable.");
        }

        string directory = $"{cache.TrimEnd('/')}/GitExtensions/SharedFiles/{Guid.NewGuid():N}";
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(directory);
            }
            else
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            string target = $"{directory}/{Path.GetFileName(path)}";
            File.Copy(path, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Unavailable(exception.Message, exception);
        }
    }

    private async Task<HostQueryResult> QueryHostAsync(IEnumerable<string> shellArguments, CancellationToken cancellationToken)
    {
        try
        {
            return await _query(CreateStartInfo(new HostProgram("/bin/sh"), shellArguments), cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception exception)
        {
            throw Unavailable(exception.Message, exception);
        }
    }

    /// <summary>
    ///  Removes <c>.</c> and <c>..</c> segments and repeated separators, so a path cannot leave a directory unnoticed.
    /// </summary>
    private static string Normalize(string path)
    {
        List<string> segments = [];
        foreach (string segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (segments.Count != 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment != ".")
            {
                segments.Add(segment);
            }
        }

        return "/" + string.Join('/', segments);
    }

    private static bool IsWithin(string path, string directory)
        => path == directory || path.StartsWith(directory + "/", StringComparison.Ordinal);

    private static HostUnavailableException Unavailable(string reason, Exception? innerException = null)
    {
        string message = $"Host programs are not available in this Flatpak installation. {reason}";
        return innerException is null ? new HostUnavailableException(message) : new HostUnavailableException(message, innerException);
    }
}
