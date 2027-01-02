using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace GitCommands;

public static partial class PathUtil
{
    private static readonly IEnvironmentAbstraction EnvironmentAbstraction = new EnvironmentAbstraction();
    private static readonly IEnvironmentPathsProvider EnvironmentPathsProvider = new EnvironmentPathsProvider(EnvironmentAbstraction);

    // Windows build 21354 supports wsl.localhost too, not supported for WSL Git
    private const string WslPrefix = @"\\wsl$\";
    private const string WslLocalhostPrefix = @"\\wsl.localhost\";

    public static readonly char PosixDirectorySeparatorChar = '/';
    public static readonly char NativeDirectorySeparatorChar = Path.DirectorySeparatorChar;

    /// <summary>The user's profile folder path.</summary>
    // TODO verify whether the user profile contains forwards/backwards slashes on other platforms
    public static readonly string UserProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly StringComparison _pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly SearchValues<char> _questionMarkAndHashSearchValues = SearchValues.Create('?', '#');

    [GeneratedRegex(@"^(\w+):\/\/([\S]+)", RegexOptions.ExplicitCapture)]
    private static partial Regex DriveLetterRegex { get; }

    /// <summary>
    ///  Indicates whether the given character can be used in a git branch name (and in a file path).
    /// </summary>
    public static bool IsValidPathChar(char c)
    {
        // '"', '<' and '>' have to be named explicitly since .NET Core, which removed them from
        // Path.GetInvalidPathChars(). Windows still refuses them in a file name, so a branch using
        // one of them could not be written as a loose ref.
        return c is (> ' ' and < '~' and not ('^' or ':' or '"' or '<' or '>')) &&
                Array.IndexOf(Path.GetInvalidPathChars(), c) < 0;
    }

    /// <summary>Replaces native path separator with posix path separator (/).</summary>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ToPosixPath(this string? path)
    {
        return path?.Replace(NativeDirectorySeparatorChar, PosixDirectorySeparatorChar);
    }

    /// <summary>Replaces '/' with native path separator.</summary>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ToNativePath(this string? path)
    {
        return path?.Replace(PosixDirectorySeparatorChar, NativeDirectorySeparatorChar);
    }

    /// <summary>Replaces native path separator with posix path separator (/) and drive letter X: with /mnt/x for use in WSL.</summary>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ToWslPath(this string? path)
    {
        return path?.ToMountPath("/mnt/");
    }

    /// <summary>Replaces native path separator with posix path separator (/) and drive letter X: with /cygdrive/x.</summary>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ToCygwinPath(this string? path)
    {
        return path?.ToMountPath("/cygdrive/");
    }

    /// <summary>Replaces native path separator with posix path separator (/) and drive letter X: with /prefix/x.</summary>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ToMountPath(this string? path, string prefix)
    {
        if (path is null)
        {
            return null;
        }

        path = path.ToPosixPath();
        if (path.Length >= 2 && path[1] == ':')
        {
            char drive = char.ToLowerInvariant(path[0]);
            if (drive is (>= 'a' and <= 'z'))
            {
                return $"{prefix}{drive}{path[2..]}";
            }
        }

        return path;
    }

    /// <summary>
    /// Removes any trailing path separator character from the end of <paramref name="dirPath"/>.
    /// </summary>
    [return: NotNullIfNotNull(nameof(dirPath))]
    public static string? RemoveTrailingPathSeparator(this string? dirPath)
    {
        if (dirPath?.Length > 0 &&
            (dirPath[^1] == NativeDirectorySeparatorChar ||
             dirPath[^1] == PosixDirectorySeparatorChar))
        {
            return dirPath[..^1];
        }

        return dirPath;
    }

    /// <summary>
    /// Code guideline: "A directory path should always end with / or \.
    /// Better use Path.Combine instead of Setting.PathSeparator"
    ///
    /// This method can be used to add (or keep) a trailing path separator character to a directory path.
    /// </summary>
    [return: NotNullIfNotNull(nameof(dirPath))]
    public static string? EnsureTrailingPathSeparator(this string? dirPath, bool posix = false)
    {
        if (!string.IsNullOrEmpty(dirPath) &&
            dirPath[^1] != NativeDirectorySeparatorChar &&
            dirPath[^1] != PosixDirectorySeparatorChar)
        {
            dirPath += posix ? PosixDirectorySeparatorChar : NativeDirectorySeparatorChar;
        }

        return dirPath;
    }

    public static bool IsLocalFile(string fileName)
    {
        return !DriveLetterRegex.IsMatch(fileName);
    }

    public static bool CanBeGitURL(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return (Uri.IsWellFormedUriString(url, UriKind.Absolute) && url.IndexOfAny(_questionMarkAndHashSearchValues) == -1)
               || url.EndsWith(".git", StringComparison.CurrentCultureIgnoreCase)
               || url.EndsWith(".git/", StringComparison.CurrentCultureIgnoreCase)
               || GitModule.IsValidGitWorkingDir(url);
    }

    public static string GetFileName(string fileName)
    {
        ReadOnlySpan<char> pathSeparators = [NativeDirectorySeparatorChar, PosixDirectorySeparatorChar];
        int pos = fileName.LastIndexOfAny(pathSeparators);
        if (pos != -1)
        {
            fileName = fileName[(pos + 1)..];
        }

        return fileName;
    }

    public static string NormalizePath(this string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        if (path == ".")
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(Resolve(path));
        }
        catch (UriFormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    ///  Replaces <c>\\wsl.localhost\</c> with <c>\\wsl$\</c>, if found. Else returns the <paramref name="path"/> untouched.
    /// </summary>
    /// <param name="path">The path to normalize.</param>
    /// <returns>The WSL normalized path.</returns>
    public static string NormalizeWslPath(this string path)
    {
        // NOTE: path is expected to be already normalized!

        if (!IsWslLocalhostPrefixPath(path))
        {
            return path;
        }

        return path.Replace(WslLocalhostPrefix, WslPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// WSL links are not fully supported by the Windows or .NET
    /// This is a workaround to handle symbolic links to .git directories in WSL,
    /// other use cases are not considered.
    /// Note especially that this method is not checking if the link points to a file or directory.
    /// </summary>
    /// <param name="path">The path to check.</param>
    /// <returns><see langword="true"/> if the path seem to be a link; otherwise, <see langword="false"/>.</returns>
    public static bool IsWslLink(string path)
    {
        // FileAttributes.ReparsePoint is a 'reasonable' indicator for a WSL link.
        // File.Exists() (without trailing separator) is true but
        // Directory.Exists() is false for links to both files and directories.
        // To access these paths, native WSL utilities are required.
        return IsWslPrefixPath(path)
             && File.Exists(RemoveTrailingPathSeparator(path))
             && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    }

    public static string Resolve(string path, string relativePath = "")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Resolve: no path.", nameof(path));
        }

        return IsWslPrefixPath(path) ? ResolveWsl(path, relativePath) : ResolveRelativePath(path, relativePath);
    }

    /// <summary>
    /// Special handling of on purpose invalid WSL machine name in Windows 10.
    /// </summary>
    internal static string ResolveWsl(string path, string relativePath = "")
    {
        if (string.IsNullOrWhiteSpace(path) || !IsWslPrefixPath(path))
        {
            throw new ArgumentException("ResolveWsl: no path.", nameof(path));
        }

        // Temporarily replace machine name with a valid name (remove $ sign from \\wsl$\)
        path = path.Remove(5, 1);

        path = ResolveRelativePath(path, relativePath);

        // Revert temporary replacement of WSL machine name (add $ sign back)
        return path.Insert(5, "$");
    }

    private static string ResolveRelativePath(string path, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("ResolveRelativePath: no path.", nameof(path));
        }

        Uri tempPath = new(path);
        if (!string.IsNullOrEmpty(relativePath))
        {
#pragma warning disable SYSLIB0013 // 'Uri.EscapeUriString(string)' is obsolete
            tempPath = new Uri(tempPath, Uri.EscapeUriString(relativePath));
#pragma warning restore SYSLIB0013 // 'Uri.EscapeUriString(string)' is obsolete
            return Uri.UnescapeDataString(tempPath.LocalPath);
        }

        return tempPath.LocalPath;
    }

    /// <summary>
    /// Check if the path is any known path for WSL that may require special handling
    /// </summary>
    /// <param name="path">Path to check</param>
    /// <returns><see langword="true"/> if a path is a known WSL path; otherwise, <see langword="false"/>.</returns>
    public static bool IsWslPath(this string? path)
    {
        return !string.IsNullOrWhiteSpace(path)
            && (IsWslPrefixPath(path) || IsWslLocalhostPrefixPath(path));
    }

    /// <summary>
    ///  Check if the path starts with '\\wsl.localhost\'.
    /// </summary>
    /// <param name="path">Path to check</param>
    /// <returns><see langword="true"/> if the path starts with '\\wsl.localhost\'; otherwise, <see langword="false"/>.</returns>
    private static bool IsWslLocalhostPrefixPath(string path) => path.StartsWith(WslLocalhostPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Check if the path is has handled specially for WSL
    /// </summary>
    /// <param name="path">Path to check</param>
    /// <returns><see langword="true"/> if the path is a WSL path with internal handling; otherwise, <see langword="false"/>.</returns>
    private static bool IsWslPrefixPath(string path) => path.StartsWith(WslPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Get the name of the distribution (like "Ubuntu-20.04") for WSL2 paths.
    /// </summary>
    /// <param name="path">The directory path.</param>
    /// <returns>The name of the distro or empty for non WSL2 paths</returns>
    public static string GetWslDistro(string? path)
    {
        int distroLen = GetWslDistroLength(path);
        return distroLen <= 0 ? "" : path!.Substring(WslPrefix.Length, distroLen);

        static int GetWslDistroLength(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !IsWslPrefixPath(path))
            {
                return -1;
            }

            return path.IndexOfAny(['\\', '/'], WslPrefix.Length) - WslPrefix.Length;
        }
    }

    /// <summary>
    /// Convert a path for the Git executable.
    /// For Windows Git (native for the app) the path is unchanged, for WSL Git the path may be converted.
    /// </summary>
    /// <param name="path">The path as seen by the Git Extensions Windows (native) application.</param>
    /// <param name="wslDistro">The name of the distro or empty for non WSL paths.</param>
    /// <returns>The Posix path if Windows Git (not a WSL distro), WSL path for WSL Git.</returns>
    public static string GetPathForGitExecution(string? path, string? wslDistro)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path ?? "";
        }

        if (string.IsNullOrEmpty(wslDistro))
        {
            return path.ToPosixPath();
        }

        string pathDistro = GetWslDistro(path);
        if (!string.IsNullOrEmpty(pathDistro))
        {
            // Unexpected but not handled as an error
            if (pathDistro != wslDistro)
            {
                return path.ToPosixPath();
            }

            return path[(WslPrefix.Length + pathDistro.Length)..].ToPosixPath();
        }

        if (path.Length > 2 && char.IsLetter(path[0]) && path[1] == ':')
        {
            return $"/mnt/{char.ToLower(path[0])}{path[2..].ToPosixPath()}";
        }

        return path.ToPosixPath();
    }

    /// <summary>
    /// Convert a path to Windows format, native to the application.
    /// If the app is supported on other OSes, the method should be renamed.
    /// </summary>
    /// <param name="path">The path as seen by the Git executable, possibly WSL Git.</param>
    /// <param name="wslDistro">The name of the distro or empty for non WSL paths.</param>
    /// <returns>The path in Windows format with native file separators.</returns>
    public static string GetWindowsPath(string? path, string? wslDistro)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(wslDistro) || path.StartsWith($"{WslPrefix}"))
        {
            return path?.ToNativePath() ?? "";
        }

        if (path.StartsWith("/mnt/") && path.Length > 7)
        {
            return $"{char.ToUpper(path[5])}:{path[6..]}".ToNativePath();
        }

        if (path[0] is '\\' or '/')
        {
            return $@"{WslPrefix}{wslDistro}{path}".ToNativePath();
        }

        return $@"{WslPrefix}{wslDistro}\{path}".ToNativePath();
    }

    /// <summary>
    ///  Gets the path of a program which is given by its name only, e.g. "explorer.exe" or "git",
    ///  without relying on the current directory.
    /// </summary>
    /// <remarks>
    ///  Windows would start the file in the current directory instead of the one in the system directory or PATH.
    ///  The current directory can be the working directory of a repository, which can contain any program.
    ///  Apart from this, the order of the directories is the same.
    /// </remarks>
    /// <returns>An absolute path for a bare Windows program name, otherwise the original value.</returns>
    public static string GetProgramPath(string program)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(program) || !IsNameOnly(program))
        {
            return program;
        }

        string fileName = Path.HasExtension(program) ? program : $"{program}.exe";
        string[] directories = [AppContext.BaseDirectory, Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows)];

        // If the program is not found, return a path which does not exist, so that the start fails
        return directories.Concat(EnvironmentPathsProvider.GetEnvironmentValidPaths())
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Join(directory, fileName))
            .FirstOrDefault(File.Exists)
            ?? Path.Join(AppContext.BaseDirectory, fileName);
    }

    public static string GetRepositoryName(string? repositoryUrl)
    {
        string name = "";

        if (repositoryUrl is not null)
        {
            const string standardRepositorySuffix = ".git";
            string path = (Uri.IsWellFormedUriString(repositoryUrl, UriKind.Absolute) || repositoryUrl.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
                ? System.Net.WebUtility.UrlDecode(repositoryUrl)
                : repositoryUrl)
                .TrimEnd('\\', '/');

            if (path.EndsWith(standardRepositorySuffix))
            {
                path = path[..^standardRepositorySuffix.Length];
            }

            if (path.Contains('\\') || path.Contains('/'))
            {
                name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
            }
        }

        return name;
    }

    private static bool IsNameOnly(string path)
        => Path.GetFileName(path) == path;

    /// <summary>
    ///  Looks for an executable at the supplied path or in fully qualified directories on PATH.
    ///  A bare executable name does not implicitly search the current directory.
    /// </summary>
    /// <param name="executableNameOrPath">The executable name or path, including its extension.</param>
    /// <param name="fullPath">The full path of the executable, if found.</param>
    /// <returns><see langword="true"/> if the executable was found; otherwise <see langword="false"/>.</returns>
    public static bool TryFindFullPath(string executableNameOrPath, [NotNullWhen(returnValue: true)] out string? fullPath)
    {
        try
        {
            // Do not look for a name in the current directory, see GetProgramPath
            if (!IsNameOnly(executableNameOrPath) && File.Exists(executableNameOrPath))
            {
                fullPath = Path.GetFullPath(executableNameOrPath);
                return true;
            }

            foreach (string path in EnvironmentPathsProvider.GetEnvironmentValidPaths().Where(Path.IsPathFullyQualified))
            {
                fullPath = Path.Join(path, executableNameOrPath);
                if (File.Exists(fullPath))
                {
                    return true;
                }
            }
        }
        catch
        {
            // do nothing
        }

        fullPath = null;
        return false;
    }

    /// <summary>
    ///  Looks for a shell in an installation of Git for Windows.
    /// </summary>
    /// <param name="gitDir">The installation directory of Git for Windows.</param>
    /// <param name="shell">The file name of the shell, e.g. <c>sh.exe</c>.</param>
    /// <param name="shellPath">The path of the shell, if it was found.</param>
    /// <returns><see langword="true"/> if the shell was found; otherwise <see langword="false"/>.</returns>
    internal static bool TryFindShellInGitDir(string gitDir, string shell, [NotNullWhen(returnValue: true)] out string? shellPath)
    {
        // git-bash.exe sits in the installation directory itself, while sh.exe and bash.exe are
        // shipped below it - so looking in the installation directory alone never finds them, and
        // an unrelated shell which happens to be in the PATH would be preferred over the one which
        // belongs to the configured Git.
        //
        // "usr/bin" is searched before "bin": "bin/bash.exe" is a thin compatibility wrapper around
        // the real MSYS2 bash in "usr/bin", and running mintty against the wrapper instead of the
        // real shell breaks its detection of when an interactive git command has finished (#13312 -
        // a regression from when this method started looking below gitDir at all).
        foreach (string dir in new[] { gitDir, Path.Join(gitDir, "usr", "bin"), Path.Join(gitDir, "bin") })
        {
            shellPath = Path.Join(dir, shell);
            if (File.Exists(shellPath))
            {
                return true;
            }
        }

        shellPath = null;
        return false;
    }

    public static bool TryFindShellPath(string shell, [NotNullWhen(returnValue: true)] out string? shellPath)
    {
        try
        {
            // A configured LinuxToolsDir is explicit user intent (its own doc comment gives
            // "C:\Program Files\Git\usr\bin" as the example), so it must win over guessing at a
            // Git installation below ProgramW6432/ProgramFilesX86 - otherwise the guess can find a
            // shell first and silently override what the user configured (#13312).
            string linuxToolsDir = AppSettings.LinuxToolsDir;
            if (!string.IsNullOrEmpty(linuxToolsDir))
            {
                shellPath = Path.Join(linuxToolsDir, shell);
                if (File.Exists(shellPath))
                {
                    return true;
                }
            }

            string? programW6432 = EnvironmentAbstraction.GetEnvironmentVariable("ProgramW6432");
            if (!string.IsNullOrEmpty(programW6432) && TryFindShellInGitDir(Path.Join(programW6432, "Git"), shell, out shellPath))
            {
                return true;
            }

            string programFilesX86 = EnvironmentAbstraction.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86) && TryFindShellInGitDir(Path.Join(programFilesX86, "Git"), shell, out shellPath))
            {
                return true;
            }

            if (TryFindFullPath(shell, out shellPath))
            {
                return true;
            }
        }
        catch
        {
            // do nothing
        }

        shellPath = null;
        return false;
    }

    /// <summary>
    /// Check if a folder path is inside the user's profile folder.
    /// </summary>
    /// <param name="path">a folder path</param>
    /// <returns><see langword="true"/> if folder is inside the user's profile folder; otherwise, <see langword="false"/>.</returns>
    public static bool IsInUserProfile(string path)
        => path.StartsWith(UserProfilePath, _pathComparison);

    public static string GetDisplayPath(string path)
    {
        if (IsInUserProfile(path))
        {
            int length = path.Length - UserProfilePath.Length;
            if (path.EndsWith('/') || path.EndsWith('\\'))
            {
                length--;
            }

            return $"~{path.Substring(UserProfilePath.Length, length)}";
        }

        return path;
    }

    public static IEnumerable<string> FindAncestors(string path)
    {
        path = path.RemoveTrailingPathSeparator();

        if (string.IsNullOrWhiteSpace(path))
        {
            yield break;
        }

        while (true)
        {
            path = Path.GetDirectoryName(path)!;

            if (string.IsNullOrEmpty(path))
            {
                yield break;
            }

            yield return path.EnsureTrailingPathSeparator();
        }
    }

    public static string FindInFolders(this string fileName, IEnumerable<string?> folders)
    {
        foreach (string? location in folders)
        {
            if (string.IsNullOrWhiteSpace(location))
            {
                continue;
            }

            string? fullName;
            if (Path.IsPathRooted(location))
            {
                fullName = FindFile(location, fileName);
                if (fullName is not null)
                {
                    return fullName;
                }

                continue;
            }

            fullName = FindFileInEnvVarFolder("LOCALAPPDATA", Path.Join("Programs", location), fileName)
                ?? FindFileInEnvVarFolder("ProgramFiles", location, fileName)
                ?? FindFileInEnvVarFolder("ProgramW6432", location, fileName);
            if (fullName is not null)
            {
                return fullName;
            }

            if (IntPtr.Size == 8 || (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432"))))
            {
                fullName = FindFileInEnvVarFolder("ProgramFiles(x86)", location, fileName);
                if (fullName is not null)
                {
                    return fullName;
                }
            }
        }

        return string.Empty;

        static string? FindFileInEnvVarFolder(string environmentVariable, string location, string fileName1)
        {
            string? envVarFolder = Environment.GetEnvironmentVariable(environmentVariable);
            if (string.IsNullOrEmpty(envVarFolder))
            {
                return null;
            }

            string path = Path.Join(envVarFolder, location);
            if (!Directory.Exists(path))
            {
                return null;
            }

            return FindFile(path!, fileName1);
        }

        static string? FindFile(string location, string fileName1)
        {
            string fullName = Path.Join(location, fileName1);
            if (File.Exists(fullName))
            {
                return fullName;
            }

            return null;
        }
    }

    /// <summary>
    ///  Deletes the requested folder recursively.
    /// </summary>
    /// <returns>
    ///  <see langword="true" /> if the folder is absent or successfully removed; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryDeleteDirectory(this string? path, [NotNullWhen(returnValue: false)] out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return true;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Checks <paramref name="checkExists"/> for every path concurrently, so a single
    /// slow or dead path (e.g. a disconnected mapped drive) does not serialize the
    /// blocking checks for all the others.
    /// </summary>
    /// <remarks>
    ///  A check that throws for a path (e.g. an inaccessible location) is treated as
    ///  "does not exist" so that one bad path cannot abort the whole parallel scan.
    /// </remarks>
    public static bool[] CheckExistsInParallel(IEnumerable<string> paths, Func<string, bool> checkExists)
    {
        string[] pathArray = paths.ToArray();
        bool[] exists = new bool[pathArray.Length];
        if (pathArray.Length == 0)
        {
            return exists;
        }

        Parallel.For(0, pathArray.Length, i =>
        {
            try
            {
                exists[i] = checkExists(pathArray[i]);
            }
            catch (Exception)
            {
                // A path that cannot be checked (e.g. an inaccessible or disconnected
                // location) must not abort the whole parallel scan; treat it as "does
                // not exist" so the worktree is reported as deleted.
                exists[i] = false;
            }
        });

        return exists;
    }

    internal readonly struct TestAccessor
    {
        public static bool IsWslLocalhostPrefixPath(string path) => PathUtil.IsWslLocalhostPrefixPath(path);
        public static bool IsWslPrefixPath(string path) => PathUtil.IsWslPrefixPath(path);
    }
}
