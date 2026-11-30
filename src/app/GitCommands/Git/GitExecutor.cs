using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;

namespace GitCommands.Git;

/// <summary>
///  Provides a minimal git execution context for lightweight repository operations such as reading the current branch.
/// </summary>
internal sealed class GitExecutor : IGitExecutor
{
    private static Encoding? _systemEncoding;

    private readonly IGitDirectoryResolver _gitDirectoryResolverInstance;

    public bool IsReftableRepo { get; set; }

    public GitExecutor(IGitDirectoryResolver gitDirectoryResolver, string? workingDir)
    {
        _gitDirectoryResolverInstance = gitDirectoryResolver;

        WorkingDir = (workingDir ?? "").NormalizePath().NormalizeWslPath().EnsureTrailingPathSeparator();
        GitWindowsExecutable = new Executable(() => AppSettings.GitCommand, WorkingDir);
        GitWindowsCommandRunner = new GitCommandRunner(GitWindowsExecutable, () => SystemEncoding);

        WslDistro = AppSettings.WslGitEnabled ? PathUtil.GetWslDistro(WorkingDir) : "";
        if (!string.IsNullOrEmpty(WslDistro))
        {
            // In some WSL environments the current working directory is not passed along to the git command without using the `--cd` argument. Adding it to
            // the command line is required for these environments. For those that do not need it using the argument is just redundant.
            // `--exec` bypasses the distro's default login shell. Without it, wsl.exe re-parses the git command line through that shell
            // (e.g. zsh), which glob-expands patterns like "--exclude=refs/sessions/**" before git ever sees them. zsh's default
            // "nomatch" behaviour then aborts the whole command with a non-zero exit and no output when the pattern matches nothing,
            // which silently empties revision/diff output for any repo whose distro defaults to zsh (or any shell) with that setting.
            //
            // The `-c` wrapper sources the user's shell rc file before running git, so that shell-level configuration
            // (e.g. an auto-launched ssh-agent) is available to the git process. The shell is the distro's default
            // (detected once per distro, e.g. zsh for zsh users) rather than a hardcoded bash, so users of other shells
            // get their own rc file sourced. The git command and its arguments are passed as separate argv entries ($0 and
            // $@) rather than as a shell string, so they are not re-parsed or glob-expanded.
            (string shell, string configFile) = GetWslShellAndConfigFile(WslDistro);
            GitExecutable = new Executable(() => AppSettings.WslCommand, WorkingDir, $"-d {WslDistro} --cd {WorkingDir.RemoveTrailingPathSeparator().Quote()} --exec {shell} -c \"source {configFile} 2>/dev/null; exec \\\"$0\\\" \\\"$@\\\"\" {AppSettings.WslGitCommand} ");
            GitCommandRunner = new GitCommandRunner(GitExecutable, () => SystemEncoding);
        }
        else
        {
            GitExecutable = GitWindowsExecutable;
            GitCommandRunner = GitWindowsCommandRunner;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    ///  Setter is needed for tests that need to replace the GitCommandRunner with a mock.
    /// </remarks>
    public IGitCommandRunner GitCommandRunner { get; private set; }

    /// <inheritdoc />
    /// <remarks>
    ///  Setter is needed for tests that need to replace the GitExecutable with a mock.
    /// </remarks>
    public IExecutable GitExecutable { get; private set; }

    /// <summary>
    ///  Gets the system encoding.
    /// </summary>
    public static Encoding SystemEncoding => _systemEncoding ??= new SystemEncodingReader().Read();

    public string WorkingDir { get; init; }

    /// <summary>
    ///  Gets the  Windows Git executable associated with this executor.
    /// </summary>
    /// <remarks>
    ///  Setter is needed for tests that need to replace the GitWindowsExecutable with a mock.
    /// </remarks>
    public IExecutable GitWindowsExecutable { get; private set; }

    public IGitCommandRunner GitWindowsCommandRunner { get; }

    public string WslDistro { get; }

    /// <summary>
    ///  Gets the ".git" directory path.
    /// </summary>
    public string GetGitDirectory()
    {
        return GetGitDirectory(WorkingDir);
    }

    /// <summary>
    ///  Gets the path to the Git directory associated with the specified repository path.
    /// </summary>
    /// <param name="repositoryPath">The file system path to the root of the repository. This path must refer to an existing Git repository.</param>
    /// <returns>
    ///  The path to the Git directory for the specified repository, or null if the path does not correspond to a
    ///  valid Git repository.
    /// </returns>
    internal string GetGitDirectory(string repositoryPath)
    {
        return _gitDirectoryResolverInstance.Resolve(repositoryPath);
    }

    // The default shell (and its rc file) is a stable per-distro property, so it is probed once and cached.
    private static readonly ConcurrentDictionary<string, (string Shell, string ConfigFile)> _wslShellCache = new(StringComparer.OrdinalIgnoreCase);

    private static (string Shell, string ConfigFile) GetWslShellAndConfigFile(string distro)
        => _wslShellCache.GetOrAdd(distro, distro =>
        {
            string shell = ProbeDefaultShell(distro);
            return (shell, GetConfigFile(shell));
        });

    // Resolves the distro's default login shell (field 7 of the user's /etc/passwd entry). Falls back to bash when the
    // probe is not possible (e.g. no WSL on the host) so the command line degrades to the previous behaviour.
    private static string ProbeDefaultShell(string distro)
    {
        try
        {
            var probe = new Executable(() => AppSettings.WslCommand, "", $"-d {distro} --exec sh -c \"getent passwd $(id -un) | cut -d: -f7\"");
            using var process = probe.Start(redirectOutput: true, outputEncoding: Encoding.UTF8, throwOnErrorExit: false);
            string shell = process.StandardOutput.ReadToEnd().Trim();
            int exitCode = process.WaitForExit();

            // wsl.exe writes its diagnostics (e.g. "no distribution with the supplied name") to stdout, sometimes in UTF-16,
            // and may still exit 0. The output is only trusted when it looks like a single shell name or path: no whitespace
            // and no null bytes (a UTF-16 diagnostic decoded as UTF-8 leaves a null byte after every character).
            return exitCode == 0 && IsValidShellName(shell) ? shell : "bash";
        }
        catch
        {
            return "bash";
        }
    }

    private static bool IsValidShellName(string shell)
        => !string.IsNullOrWhiteSpace(shell) && !shell.Any(static c => char.IsWhiteSpace(c) || c == '\0');

    // Maps a shell to the rc file that holds the user's shell-level configuration. Unknown shells fall back to ~/.profile;
    // a missing file is a no-op because the `source` is guarded with `2>/dev/null`.
    private static string GetConfigFile(string shell)
    {
        string name = shell;
        int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        return name.ToLowerInvariant() switch
        {
            "bash" => "~/.bashrc",
            "zsh" => "~/.zshrc",
            "ksh" or "ksh93" => "~/.kshrc",
            "fish" => "~/.config/fish/config.fish",
            _ => "~/.profile"
        };
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(GitExecutor executor)
    {
        public IExecutable GitExecutable
        {
            get => executor.GitExecutable;
            set => executor.GitExecutable = value;
        }

        public IExecutable GitWindowsExecutable
        {
            get => executor.GitWindowsExecutable;
            set => executor.GitWindowsExecutable = value;
        }

        public IGitCommandRunner GitCommandRunner
        {
            get => executor.GitCommandRunner;
            set => executor.GitCommandRunner = value;
        }
    }
}
