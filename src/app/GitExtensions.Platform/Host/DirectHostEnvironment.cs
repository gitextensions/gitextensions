using System.ComponentModel;
using System.Diagnostics;

namespace GitExtensions.Platform.Host;

/// <summary>
///  The host environment of an installation that is not sandboxed away from the host: programs start directly and
///  every path means the same thing to them.
/// </summary>
public sealed class DirectHostEnvironment : IHostEnvironment
{
    private const string DefaultWindowsExecutableExtensions = ".COM;.EXE;.BAT;.CMD";

    // Homebrew's prefixes on Apple silicon and Intel. Applications started from Finder do not inherit them on PATH.
    private static readonly string[] _homebrewDirectories = ["/opt/homebrew/bin", "/usr/local/bin"];

    private readonly OperatingSystemFamily _os;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly Func<string, bool> _isExecutable;
    private readonly HostQuery _query;

    public DirectHostEnvironment()
        : this(
            AppPlatform.IsWindows ? OperatingSystemFamily.Windows : AppPlatform.IsMacOS ? OperatingSystemFamily.MacOS : OperatingSystemFamily.Linux,
            Environment.GetEnvironmentVariable,
            IsExecutableFile,
            HostProcess.QueryAsync)
    {
    }

    internal DirectHostEnvironment(
        OperatingSystemFamily os,
        Func<string, string?> getEnvironmentVariable,
        Func<string, bool> isExecutable,
        HostQuery query)
    {
        _os = os;
        _getEnvironmentVariable = getEnvironmentVariable;
        _isExecutable = isExecutable;
        _query = query;
    }

    public async Task<HostProgram?> LocateAsync(string name, IReadOnlyCollection<string>? flatpakAppIds = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string? executable = FindExecutable(name);
        if (executable is not null)
        {
            return new HostProgram(executable);
        }

        if (_os != OperatingSystemFamily.Linux || flatpakAppIds is not { Count: > 0 } || FindExecutable("flatpak") is not string flatpak)
        {
            return null;
        }

        ProcessStartInfo request = new(flatpak);
        request.ArgumentList.Add("list");
        request.ArgumentList.Add("--app");
        request.ArgumentList.Add("--columns=application");
        HostQueryResult result;
        try
        {
            result = await _query(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Win32Exception exception)
        {
            Trace.TraceWarning($"Cannot list installed Flatpak applications: {exception.Message}");
            return null;
        }

        if (result.ExitCode != 0)
        {
            Trace.TraceWarning($"Cannot list installed Flatpak applications: {result.Error}");
            return null;
        }

        HashSet<string> installed = HostProcess.ParseLines(result.Output);
        string? appId = flatpakAppIds.FirstOrDefault(installed.Contains);
        return appId is null ? null : new HostProgram(flatpak, ["run", appId]);
    }

    public ProcessStartInfo CreateStartInfo(
        HostProgram program,
        IEnumerable<string> arguments,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(arguments);
        ProcessStartInfo startInfo = new(program.Executable) { UseShellExecute = false };
        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (string argument in program.PrefixArguments.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach ((string name, string value) in environment)
            {
                startInfo.Environment[name] = value;
            }
        }

        return startInfo;
    }

    public Process Launch(HostProgram program, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        ProcessStartInfo startInfo = CreateStartInfo(program, arguments, workingDirectory);
        return Process.Start(startInfo) ?? throw new InvalidOperationException($"{startInfo.FileName} could not start.");
    }

    public string? HostPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return path;
    }

    public string ShareFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return path;
    }

    private string? FindExecutable(string name)
    {
        char separator = _os == OperatingSystemFamily.Windows ? '\\' : '/';
        if (Path.IsPathRooted(name) || name.Contains('/') || name.Contains(separator))
        {
            return GetCandidates(name).FirstOrDefault(_isExecutable);
        }

        IEnumerable<string> directories = (_getEnvironmentVariable("PATH") ?? string.Empty)
            .Split(_os == OperatingSystemFamily.Windows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(directory => directory.Trim('"'))
            .Where(directory => directory.Length != 0);
        if (_os == OperatingSystemFamily.MacOS)
        {
            directories = directories.Concat(_homebrewDirectories);
        }

        return directories
            .SelectMany(directory => GetCandidates(directory.EndsWith(separator) ? directory + name : directory + separator + name))
            .FirstOrDefault(_isExecutable);
    }

    /// <summary>
    ///  On Windows a name runs with one of the <c>PATHEXT</c> extensions unless it already ends with one.
    /// </summary>
    private IEnumerable<string> GetCandidates(string path)
    {
        if (_os != OperatingSystemFamily.Windows)
        {
            return [path];
        }

        string[] extensions = (_getEnvironmentVariable("PATHEXT") is { Length: > 0 } pathExt ? pathExt : DefaultWindowsExecutableExtensions)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            ? [path]
            : extensions.Select(extension => path + extension.ToLowerInvariant());
    }

    private static bool IsExecutableFile(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & anyExecute) != 0;
    }
}
