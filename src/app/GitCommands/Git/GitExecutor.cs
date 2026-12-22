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
            // The WSL prefix is built by WslCommandBuilder (shared with the UI process dialogs, e.g. FormProcess),
            // so that every command launched through WSL bypasses the distro's default login shell and, if enabled, sources
            // the user's shell rc file (e.g. an auto-launched ssh-agent) before running git.
            string wslPrefix = WslCommandBuilder.GetWslExecPrefix(WslDistro, WorkingDir);
            GitExecutable = new Executable(() => AppSettings.WslCommand, WorkingDir, $"{wslPrefix} {AppSettings.WslGitCommand} ");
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
