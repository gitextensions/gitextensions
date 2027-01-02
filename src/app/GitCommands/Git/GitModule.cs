using System.Buffers;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using GitCommands.Config;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.Patches;
using GitCommands.Remotes;
using GitCommands.Settings;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Settings;
using GitExtUtils;
using GitUI;
using GitUIPluginInterfaces;
using Microsoft;
using Microsoft.VisualStudio.Threading;

namespace GitCommands;

/// <summary>Provides manipulation with git module.
/// <remarks>Several instances may be created for submodules.</remarks></summary>
[DebuggerDisplay("GitModule ( {" + nameof(WorkingDir) + "} )")]
public sealed partial class GitModule : IGitModule
{
    private const string GitError = "Git Error";

    private static readonly Encoding _defaultEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly SearchValues<char> _spaceAndTabSearchValues = SearchValues.Create(' ', '\t');

    // the amount of lines we must skip in order to get to an annotated tag's message when doing git cat-file -p <tag_name>
    private static readonly int StandardCatFileTagHeaderLength = 5;

    public static readonly string NoNewLineAtTheEnd = "\\ No newline at end of file";
    public static CommandCache GitCommandCache { get; } = new();

    private readonly IGitExecutorProvider _executorProvider;
    private readonly IGitExecutor _executor;
    private readonly Lock _lock = new();
    private readonly IIndexLockManager _indexLockManager;
    private static readonly GitTreeParser _gitTreeParser = new();
    private readonly IRevisionDiffProvider _revisionDiffProvider = new RevisionDiffProvider();
    private readonly GetAllChangedFilesOutputParser _getAllChangedFilesOutputParser;
    private FrozenDictionary<string, Color>? _remoteColors;
    private int _remoteColorsVersion;

    // Parse lines of format:
    //
    // 69a7c7a40230346778e7eebed809773a6bc45268 refs/heads/master
    // 69a7c7a40230346778e7eebed809773a6bc45268 refs/remotes/origin/master
    // 366dfba1abf6cb98d2934455713f3d190df2ba34 refs/tags/2.51
    //
    // Lines may also use \t as a column delimiter, such as output of "ls-remote --heads origin".
    [GeneratedRegex(@"^(?<objectid>[0-9a-f]{40})[ \t](?<refname>.+)$", RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex RefRegex { get; }

    [GeneratedRegex(@"^(?<objectid>[0-9a-f]{40}) (?<origlinenum>\d+) (?<finallinenum>\d+)", RegexOptions.ExplicitCapture)]
    private static partial Regex HeaderRegex { get; }

    [GeneratedRegex(@"^(?<name>[^\t]+)\t(?<url>.+?) \((?<direction>fetch|push)\)(?:(?# ignore trailing options)\s*\[[^\]]*])?$", RegexOptions.ExplicitCapture)]
    private static partial Regex RemoteVerboseLineRegex { get; }

    [GeneratedRegex(@"(\\(?<octal>[0-7]{3}))+", RegexOptions.ExplicitCapture)]
    private static partial Regex EscapedOctalCodePointRegex { get; }

    // The executable (possibly quoted) directly followed by the subcommand, as git starts the daemon.
    [GeneratedRegex(@"^\s*(""[^""]*""|\S+)\s+fsmonitor--daemon(\s|$)", RegexOptions.ExplicitCapture)]
    private static partial Regex GitFsMonitorDaemonCommandLineRegex { get; }

    [GeneratedRegex(@"^(?<code>[\-+U ])(?<sha>[0-9a-f]{40}) (?<path>.+) \((?<branch>.+)\)$", RegexOptions.ExplicitCapture)]
    private static partial Regex ShaRegex { get; }

    [GeneratedRegex(@"^\s*(?<count>\d+)\s+(?<name>.*)$", RegexOptions.ExplicitCapture)]
    private static partial Regex ShortlogRegex { get; }

    /// <summary>
    /// Name of the WSL distro for the GitExecutable, empty string for the app native Windows Git executable.
    /// This can be seen as the Git "instance" identifier.
    /// </summary>
    public GitModule(IGitExecutorProvider executorProvider, string? workingDir)
    {
        _executorProvider = executorProvider;
        _executor = executorProvider.GetExecutor(workingDir ?? "");
        WorkingDirGitDir = _executor.GetGitDirectory();
        _indexLockManager = new IndexLockManager(this);
        _getAllChangedFilesOutputParser = new GetAllChangedFilesOutputParser(() => this);

        // If this is a submodule, populate relevant properties.
        // If this is not a submodule, these will all be null.
        (SuperprojectModule, SubmodulePath) = InitialiseSubmoduleProperties();

        return;

        (GitModule? superprojectModule, string? submodulePath) InitialiseSubmoduleProperties()
        {
            if (!IsValidGitWorkingDir())
            {
                return (null, null);
            }

            string currentPath = WorkingDir.RemoveTrailingPathSeparator();

            // Try to find an ancestor path that contains a .gitmodules file and is a valid work dir
            string? superprojectPath = PathUtil.FindAncestors(currentPath).FirstOrDefault(HasGitModulesFile);

            // If we didn't find it, but there's a .git file in the current folder, look for a gitdir:
            // line in that file that points to the location of the .git folder
            string gitDir = Path.Join(WorkingDir, ".git");
            if (superprojectPath is null && File.Exists(gitDir))
            {
                IEnumerable<string> lines;
                try
                {
                    lines = File.ReadLines(gitDir);
                }
                catch (IOException)
                {
                    // If we cannot read the .git file, assume it's not a submodule
                    // See also special handling of WSL .git symbolic links in PathUtil.IsWslLink()
                    // Symbolic links to submodule .git is not expected and not supported.
                    return (null, null);
                }

                foreach (string line in lines)
                {
                    const string gitdir = "gitdir:";

                    if (line.StartsWith(gitdir))
                    {
                        string gitPath = line[gitdir.Length..].Trim();
                        int pos = gitPath.IndexOf("/.git/modules/", StringComparison.Ordinal);
                        if (pos != -1)
                        {
                            gitPath = gitPath[..(pos + 1)].Replace('/', '\\');
                            gitPath = Path.GetFullPath(Path.Combine(WorkingDir, gitPath));
                            if (HasGitModulesFile(gitPath))
                            {
                                superprojectPath = gitPath;
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(superprojectPath) || !currentPath.ToPosixPath().StartsWith(superprojectPath.ToPosixPath()))
            {
                return (null, null);
            }

            string submodulePath = currentPath[superprojectPath.Length..].ToPosixPath();
            ConfigFile configFile = new(Path.Join(superprojectPath, ".gitmodules"));

            foreach (IConfigSection configSection in configFile.ConfigSections)
            {
                if (configSection.GetValue("path") == submodulePath.ToPosixPath())
                {
                    GitModule superprojectModule = new(_executorProvider, superprojectPath);

                    return (superprojectModule, submodulePath);
                }
            }

            return (null, submodulePath);

            static bool HasGitModulesFile(string path)
                => File.Exists(Path.Join(path, ".gitmodules")) && IsValidGitWorkingDir(path);
        }
    }

    /// <summary>
    /// GitVersion for the default GitExecutable.
    /// </summary>
    public IGitVersion GitVersion => Git.GitVersion.CurrentVersion(GitExecutable);

    public string WorkingDir => _executor.WorkingDir;

    public IExecutable GitExecutable => _executor.GitExecutable;

    public IGitCommandRunner GitCommandRunner => _executor.GitCommandRunner;

    public string GetSelectedBranch(bool emptyIfDetached = false) => Commands.GetSelectedBranch(_executor, emptyIfDetached);

    /// <summary>
    ///  Gets the system encoding.
    /// </summary>
    public static Encoding SystemEncoding => GitExecutor.SystemEncoding;

    /// <summary>
    /// Gets the location of .git directory for the current working folder.
    /// </summary>
    public string WorkingDirGitDir { get; private set; }

    /// <inherit/>
    public string GetPathForGitExecution(string? path) => PathUtil.GetPathForGitExecution(path, _executor.WslDistro);

    /// <inherit/>
    public string GetWindowsPath(string path) => PathUtil.GetWindowsPath(path, _executor.WslDistro);

    public string? SubmodulePath { get; }

    public IGitModule? SuperprojectModule { get; }

    public IGitModule GetTopModule()
    {
        IGitModule topModule = this;
        while (topModule.SuperprojectModule is not null)
        {
            topModule = topModule.SuperprojectModule;
        }

        return topModule;
    }

    private DistributedSettings? _effectiveSettings;

    public DistributedSettings EffectiveSettings
    {
        get
        {
            if (_effectiveSettings is null)
            {
                lock (_lock)
                {
                    _effectiveSettings ??= DistributedSettings.CreateEffective(module: this);
                }
            }

            return _effectiveSettings;
        }
    }

    public SettingsSource GetEffectiveSettings()
    {
        return EffectiveSettings;
    }

    public SettingsSource GetLocalSettings()
    {
        return LocalSettings;
    }

    private DistributedSettings? _localSettings;

    public DistributedSettings LocalSettings
    {
        get
        {
            if (_localSettings is null)
            {
                lock (_lock)
                {
                    _localSettings ??= new DistributedSettings(lowerPriority: null, EffectiveSettings.SettingsCache, SettingLevel.Local);
                }
            }

            return _localSettings;
        }
    }

    private GitEncodingSettingsGetter GitEncodingSettingsGetter
    {
        get
        {
            if (field is null)
            {
                lock (_lock)
                {
                    field ??= new GitEncodingSettingsGetter(new EffectiveGitConfigSettings(GitExecutable));
                }
            }

            return field;
        }
    }

    private ISettingsValueGetter EffectiveGitConfigSettings => GitEncodingSettingsGetter.SettingsValueGetter;

    private IGitConfigSettingsGetter LocalGitConfigSettings => field ??= new GitConfigSettings(GitExecutable, GitSettingLevel.Local);

    // Encoding that let us read all bytes without replacing any char
    // It is using to read output of commands, which may consist of:
    // 1) commit header (message, author, ...) encoded in CommitEncoding, recoded to LogOutputEncoding or not dependent of
    //    pretty parameter (pretty=raw - recoded, pretty=format - not recoded)
    // 2) file content encoded in its original encoding
    // 3) file path (file name is encoded in system default encoding),
    //    when core.quotepath is on, every non ASCII character is escaped
    //    with \ followed by its code as a three digit octal number
    // 4) branch, tag name, errors, warnings, hints encoded in system default encoding
    public static readonly Encoding LosslessEncoding = Encoding.GetEncoding("ISO-8859-1"); // is any better?

    public Encoding FilesEncoding => GitEncodingSettingsGetter.FilesEncoding ?? _defaultEncoding;

    public Encoding CommitEncoding => GitEncodingSettingsGetter.CommitEncoding ?? _defaultEncoding;

    public Encoding LogOutputEncoding => GitEncodingSettingsGetter.LogOutputEncoding ?? CommitEncoding;

    public IEnumerable<(string Setting, string Value)> GetAllLocalSettings() => LocalGitConfigSettings.GetAllValues();

    public void InvalidateGitSettings()
    {
        EffectiveGitConfigSettings.Invalidate();
        LocalGitConfigSettings.Invalidate();
    }

    /// <summary>
    ///  Indicates whether the <see cref="IGitExecutor.WorkingDir"/> contains a git repository.
    /// </summary>
    public bool IsValidGitWorkingDir()
    {
        return IsValidGitWorkingDir(WorkingDir);
    }

    /// <summary>
    ///  Indicates whether the specified directory contains a git repository.
    /// </summary>
    public static bool IsValidGitWorkingDir(string? dir)
    {
        if (string.IsNullOrEmpty(dir))
        {
            return false;
        }

        string dirPath = dir.EnsureTrailingPathSeparator();
        string path = dirPath + ".git";

        if (File.Exists(path) || (Directory.Exists(path) && File.Exists(Path.Join(path, "HEAD"))))
        {
            return true;
        }

        return Directory.Exists(dirPath + "info") &&
               Directory.Exists(dirPath + "objects") &&
               Directory.Exists(dirPath + "refs");
    }

    /// <summary>
    /// Asks git to resolve the given relativePath.
    /// git special folders are located in different directories depending on the kind of repo: submodule, worktree, main.
    /// See https://git-scm.com/docs/git-rev-parse#Documentation/git-rev-parse.txt---git-pathltpathgt.
    /// </summary>
    /// <param name="relativePath">A path relative to the .git directory.</param>
    /// <returns>An absolute path in Windows format.</returns>
    public string ResolveGitInternalPath(string relativePath)
    {
        GitArgumentBuilder args = new("rev-parse")
        {
            "--git-path",
            relativePath.Quote()
        };
        string gitPath = GitExecutable.GetOutput(args).Trim();

        if (gitPath.StartsWith(".git/"))
        {
            gitPath = Path.Combine(_executor.GetGitDirectory(), gitPath[".git/".Length..]);
        }

        return GetWindowsPath(gitPath);
    }

    private string? _gitCommonDirectory;
    private readonly Lock _gitCommonLock = new();

    /// <summary>
    /// Returns git common directory.
    /// https://git-scm.com/docs/git-rev-parse#Documentation/git-rev-parse.txt---git-common-dir.
    /// </summary>
    public string GitCommonDirectory
    {
        get
        {
            if (string.IsNullOrEmpty(WorkingDir))
            {
                // No directory for this module, so the common directory must be empty too
                // (should not be retrieved from the GE start directory)
                return "";
            }

            // Get a cache of the common dir
            // Lock needed as the command is called rapidly when creating the module
            if (_gitCommonDirectory is not null)
            {
                return _gitCommonDirectory;
            }

            lock (_gitCommonLock)
            {
                if (_gitCommonDirectory is null)
                {
                    GitArgumentBuilder args = new("rev-parse") { "--git-common-dir" };
                    ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);

                    string dir = GetWindowsPath(result.StandardOutput).Trim();

                    if (!result.ExitedSuccessfully || dir == ".git" || dir == "." || !Directory.Exists(dir))
                    {
                        dir = _executor.GetGitDirectory();
                    }

                    _gitCommonDirectory = dir;
                }
            }

            return _gitCommonDirectory;
        }
    }

    public bool IsBareRepository()
    {
        return WorkingDir == _executor.GetGitDirectory();
    }

    public static bool IsBareRepository(string repositoryPath)
    {
        return repositoryPath == new GitDirectoryResolver().Resolve(repositoryPath);
    }

    public bool IsSubmodule(string submodulePath)
    {
        GitArgumentBuilder args = new("submodule")
        {
            "status",
            submodulePath
        };
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);

        return result.ExitedSuccessfully || IsSubmoduleRemoved();

        bool IsSubmoduleRemoved()
            => result.StandardOutput.StartsWith("No submodule mapping found in .gitmodules for path");
    }

    public bool HasSubmodules()
    {
        return GetSubmodulesLocalPaths(recursive: false).Any();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetSubmodulesLocalPaths(bool recursive = true)
    {
        List<string> localPaths = [];
        try
        {
            DoGetSubmodulesLocalPaths(this, "", localPaths, recursive);
        }
        catch (GitConfigurationException)
        {
            // swallow any exceptions here, any config exceptions would have been shown to the user already
        }

        return localPaths;

        void DoGetSubmodulesLocalPaths(IGitModule module, string parentPath, List<string> paths, bool recurse)
        {
            List<string> submodulePaths = [.. GetSubmodulePaths(module).Select(p => Path.Combine(parentPath, p).ToPosixPath())];

            paths.AddRange(submodulePaths);

            if (recurse)
            {
                foreach (string submodulePath in submodulePaths)
                {
                    DoGetSubmodulesLocalPaths(GetSubmodule(submodulePath), submodulePath, paths, recurse);
                }
            }
        }

        IEnumerable<string> GetSubmodulePaths(IGitModule module)
        {
            ISubmodulesConfigFile configFile = module.GetSubmodulesConfigFile();
            return configFile.ConfigSections
                .Select(section => section.GetValue("path").Trim()).Where(path => !string.IsNullOrWhiteSpace(path));
        }
    }

    /// <summary>
    /// Searches from <paramref name="startDir"/> and up through the directory
    /// hierarchy for a valid git working directory. If found, the path is returned,
    /// otherwise <c>null</c>.
    /// </summary>
    public static string? TryFindGitWorkingDir(string? startDir)
    {
        string? dir = startDir?.Trim();

        while (!string.IsNullOrWhiteSpace(dir))
        {
            if (IsValidGitWorkingDir(dir))
            {
                return dir.EnsureTrailingPathSeparator();
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    public ExecutionResult Clean(CleanMode mode, bool dryRun = false, bool directories = false, string? paths = null)
    {
        return GitExecutable.Execute(
            Commands.Clean(mode, dryRun, directories, paths));
    }

    public bool EditNotes(ObjectId commitId)
    {
        GitArgumentBuilder arguments = new("notes") { "edit", commitId };
        string editor = GetEffectiveSetting("core.editor").ToLower();
        bool createWindow = !editor.Contains("gitextensions") && !editor.Contains("notepad");

        return GitExecutable.RunCommand(arguments, createWindow: createWindow, throwOnErrorExit: false);
    }

    public bool InTheMiddleOfConflictedMerge(bool throwOnErrorExit = true)
    {
        GitArgumentBuilder args = new("ls-files")
        {
            "-z",
            "--unmerged"
        };

        // Do not report errors for commands called in the background
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: throwOnErrorExit);
        return result.ExitedSuccessfully && !string.IsNullOrEmpty(result.StandardOutput);
    }

    public bool HandleConflictSelectSide(string fileName, string side, out string errorMessage)
    {
        GitArgumentBuilder args = new("checkout-index")
        {
            "-f",
            $"--stage={GetSide(side)}",
            "--",
            fileName.ToPosixPath().QuoteNE()
        };

        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);
        if (IsConflictSelectSideFailure(result))
        {
            errorMessage = FormatConflictSelectSideError(result);
            return false;
        }

        args = new GitArgumentBuilder("add")
        {
            "--",
            fileName.ToPosixPath().QuoteNE()
        };
        result = GitExecutable.Execute(args, throwOnErrorExit: false);
        if (IsConflictSelectSideFailure(result))
        {
            errorMessage = FormatConflictSelectSideError(result);
            return false;
        }

        errorMessage = string.Empty;
        return true;

        static string FormatConflictSelectSideError(ExecutionResult result)
            => $"{result.ExitCodeDisplay}: {result.AllOutput.Trim()}";

        // Both commands are silent on success, so any stdout is treated as a failure, too.
        static bool IsConflictSelectSideFailure(ExecutionResult result)
            => !result.ExitedSuccessfully || !string.IsNullOrEmpty(result.StandardOutput);
    }

    public bool HandleConflictsSaveSide(string fileName, string saveAsFileName, string side)
    {
        GitArgumentBuilder args = new("checkout-index")
        {
            $"--stage={GetSide(side)}",
            "--temp",
            "--",
            fileName.ToPosixPath().QuoteNE()
        };
        string output = GitExecutable.GetOutput(args);

        if (string.IsNullOrEmpty(output))
        {
            return false;
        }

        if (!output.StartsWith(".merge_file_"))
        {
            return false;
        }

        // Parse temporary file name from command line result
        string[] splitResult = output.Split(Delimiters.TabAndLineFeedAndCarriageReturn, StringSplitOptions.RemoveEmptyEntries);
        if (splitResult.Length != 2)
        {
            return false;
        }

        // checkout-index --temp writes the file to, and reports it relative to, the working directory
        string temporaryFileName = Path.Combine(WorkingDir, splitResult[0].Trim());

        if (!File.Exists(temporaryFileName))
        {
            return false;
        }

        bool retValue = false;
        try
        {
            if (File.Exists(saveAsFileName))
            {
                File.Delete(saveAsFileName);
            }

            File.Move(temporaryFileName, saveAsFileName);
            retValue = true;
        }
        catch
        {
        }
        finally
        {
            if (File.Exists(temporaryFileName))
            {
                File.Delete(temporaryFileName);
            }
        }

        return retValue;
    }

    public void SaveBlobAs(string saveAs, string blob, CancellationToken cancellationToken = default)
        => ThreadHelper.FileAndForget(() => SaveBlobAsAsync(saveAs, blob, cancellationToken));

    public async Task SaveBlobAsAsync(string saveAs, string blob, CancellationToken cancellationToken)
    {
        using MemoryStream? blobStream = await GetFileStreamAsync(blob, cancellationToken);
        if (blobStream is null)
        {
            return;
        }

        byte[] blobData = blobStream.ToArray();
        if (GetEffectiveSetting<AutoCRLFType>("core.autocrlf") is AutoCRLFType.@true)
        {
            if (!FileHelper.IsBinaryFileName(this, saveAs) && !FileHelper.IsBinaryFileAccordingToContent(blobData))
            {
                blobData = GitConvert.ConvertCrLfToWorktree(blobData);
            }
        }

        using FileStream stream = File.Create(saveAs);
        await stream.WriteAsync(blobData.AsMemory(0, blobData.Length), cancellationToken);
    }

    private static string GetSide(string side)
    {
        if (side.Equals("REMOTE", StringComparison.CurrentCultureIgnoreCase))
        {
            side = "3";
        }

        if (side.Equals("LOCAL", StringComparison.CurrentCultureIgnoreCase))
        {
            side = "2";
        }

        if (side.Equals("BASE", StringComparison.CurrentCultureIgnoreCase))
        {
            side = "1";
        }

        return side;
    }

    public (string? BaseFile, string? LocalFile, string? RemoteFile) CheckoutConflictedFiles(ConflictData unmergedData)
    {
        int processId = Environment.ProcessId;
        string? baseFile = CheckoutPart(1, "BASE", unmergedData.Base.Filename);
        string? localFile = CheckoutPart(2, "LOCAL", unmergedData.Local.Filename);
        string? remoteFile = CheckoutPart(3, "REMOTE", unmergedData.Remote.Filename);

        return (baseFile, localFile, remoteFile);

        string? CheckoutPart(int part, string side, string? unmerged)
        {
            string fileName = Path.Combine(WorkingDir, GetConflictPartFileName(unmergedData.Filename, side, processId));

            if (unmerged is not null)
            {
                GitArgumentBuilder args = new("checkout-index")
                {
                    "--temp",
                    $"--stage={part}",
                    "--",
                    unmergedData.Filename.QuoteNE()
                };

                // Check out the part to a temporary file
                string output = GitExecutable.GetOutput(args);

                string tempFile = Path.Combine(WorkingDir, output.SubstringUntil('\t'));

                fileName = FindAvailableFileName(fileName);

                try
                {
                    File.Move(tempFile, fileName);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine(ex);
                }

                return fileName;
            }

            return File.Exists(fileName) ? fileName : null;
        }

        static string FindAvailableFileName(string basePath) => GetAvailableFileName(basePath, File.Exists);
    }

    /// <summary>
    ///  Gets the name of the temporary file holding one side of a conflicted file.
    /// </summary>
    /// <remarks>
    ///  Uses the same scheme as git-mergetool ("folder/file_LOCAL_1234.ext"):
    ///  the extension is kept at the end so that merge tools recognize the file type.
    /// </remarks>
    private static string GetConflictPartFileName(string fileName, string side, int processId)
    {
        string extension = Path.GetExtension(fileName);
        return $"{fileName[..^extension.Length]}_{side}_{processId}{extension}";
    }

    /// <summary>
    ///  If necessary, inserts an index before the extension of the path until the file does not exist.
    /// </summary>
    private static string GetAvailableFileName(string basePath, Func<string, bool> fileExists)
    {
        string extension = Path.GetExtension(basePath);
        string stem = basePath[..^extension.Length];
        string test = basePath;

        for (int index = 1; fileExists(test) && index < 50; index++)
        {
            test = $"{stem}_{index}{extension}";
        }

        return test;
    }

    public async Task<ConflictData> GetConflictAsync(string? filename)
    {
        return (await GetConflictsAsync(filename)).SingleOrDefault();
    }

    public async Task<List<ConflictData>> GetConflictsAsync(string? filename = "")
    {
        filename = filename.ToPosixPath();

        List<ConflictData> list = [];
        GitArgumentBuilder args = new("ls-files")
        {
            "-z",
            "--unmerged",
            "--",
            filename.QuoteNE()
        };

        // ignore non-zero exit code, e.g. in case of missing submodule
        ExecutionResult result = await GitExecutable.ExecuteAsync(args, throwOnErrorExit: false).ConfigureAwait(false);
        string[] unmerged = result.StandardOutput.Split(Delimiters.NullAndLineFeed, StringSplitOptions.RemoveEmptyEntries);

        InlineArray3<ConflictedFileData> item = new();

        string? prevItemName = null;

        foreach (string line in unmerged)
        {
            int findSecondWhitespace = line.IndexOfAny(_spaceAndTabSearchValues);
            ReadOnlySpan<char> fileStage = findSecondWhitespace >= 0 ? line.AsSpan(findSecondWhitespace).Trim() : "";

            findSecondWhitespace = fileStage.IndexOfAny(_spaceAndTabSearchValues);

            ReadOnlySpan<char> hash = findSecondWhitespace >= 0 ? fileStage[..findSecondWhitespace].Trim() : "";
            fileStage = findSecondWhitespace >= 0 ? fileStage[findSecondWhitespace..].Trim() : "";

            if (fileStage.Length > 2 && int.TryParse(fileStage[..1], out int stage) && stage is (>= 1 and <= 3))
            {
                string itemName = new(fileStage[2..]);
                if (prevItemName != itemName && prevItemName is not null)
                {
                    list.Add(new ConflictData(item[0], item[1], item[2]));
                    item = new InlineArray3<ConflictedFileData>();
                }

                item[stage - 1] = new ConflictedFileData(ObjectId.Parse(hash), itemName);
                prevItemName = itemName;
            }
        }

        if (prevItemName is not null)
        {
            list.Add(new ConflictData(item[0], item[1], item[2]));
        }

        return list;
    }

    public async Task<Dictionary<IGitRef, IGitItem?>> GetSubmoduleItemsForEachRefAsync(string? filename, bool noLocks = false)
    {
        const int maxSuperRefCount = 100;
        RefsFilter refsFilter = (AppSettings.ShowSuperprojectBranches ? RefsFilter.Heads : RefsFilter.NoFilter)
            | (AppSettings.ShowSuperprojectRemoteBranches ? RefsFilter.Remotes : RefsFilter.NoFilter)
            | (AppSettings.ShowSuperprojectTags ? RefsFilter.Tags : RefsFilter.NoFilter);
        if (refsFilter == RefsFilter.NoFilter)
        {
            return [];
        }

        string? command = Commands.GetRefs(refsFilter, noLocks: noLocks, GitRefsSortBy.committerdate, GitRefsSortOrder.Descending, maxSuperRefCount);
        string refList = await GitExecutable.GetOutputAsync(command).ConfigureAwait(false);
        IReadOnlyList<IGitRef> refs = ParseRefs(refList);

        return refs.ToDictionary(r => r, r => GetSubmoduleCommitHash(filename.ToPosixPath(), r.Name));
    }

    private IGitItem? GetSubmoduleCommitHash(string? filename, string refName)
    {
        GitArgumentBuilder args = new("ls-tree")
        {
            // optimized codepath, default is "--format={_gitTreeParser.GitTreeFormat}"
            refName.Quote(),
            "--",
            filename.QuoteNE()
        };
        string output = GitExecutable.GetOutput(args);

        return _gitTreeParser.ParseSingle(output);
    }

    public int? GetCommitCount(string parent, string child, bool cache = false, bool throwOnErrorExit = true)
    {
        if (parent == child)
        {
            return 0;
        }

        GitArgumentBuilder args = new("rev-list")
        {
            parent.Quote(),
            $"^{child}".Quote(),
            "--count",
            "--"
        };
        ExecutionResult result = GitExecutable.Execute(args, cache: cache ? GitCommandCache : null, throwOnErrorExit: throwOnErrorExit);
        string output = result.StandardOutput;

        if (int.TryParse(output, out int commitCount))
        {
            return commitCount;
        }

        return null;
    }

    public (int? First, int? Second) GetCommitRangeDiffCount(ObjectId firstId, ObjectId secondId)
    {
        string second = secondId.IsArtificial ? "HEAD" : secondId.ToString();
        bool cache = !firstId.IsArtificial && !secondId.IsArtificial;
        return GetRevListLeftRightCount(firstId, second, cache, throwOnErrorExit: false);
    }

    private (int? left, int? right) GetRevListLeftRightCount(ObjectId firstId, string secondRef, bool cache, bool throwOnErrorExit = true)
    {
        string firstRef = firstId.IsArtificial ? "HEAD" : firstId.ToString();
        if (firstRef == secondRef)
        {
            return (0, 0);
        }

        GitArgumentBuilder args = new("rev-list")
        {
            $"{firstRef}...{secondRef}".Quote(),
            "--count",
            "--left-right"
        };

        ExecutionResult result = GitExecutable.Execute(args, cache: cache ? GitCommandCache : null, throwOnErrorExit: throwOnErrorExit);
        if (!result.ExitedSuccessfully)
        {
            // this is likely one of the commits in a submodule no longer existing
            return (null, null);
        }

        string[] counts = result.StandardOutput.Split(Delimiters.Tab);
        if (counts.Length == 2 && int.TryParse(counts[0], out int first) && int.TryParse(counts[1], out int second))
        {
            return (first, second);
        }

        return (null, null);
    }

    public string GetCommitCountString(ObjectId fromId, string to)
    {
        bool cache = !fromId.IsArtificial && ObjectId.TryParse(to, out ObjectId toId) && !toId.IsArtificial;
        (int? added, int? removed) = GetRevListLeftRightCount(fromId, to, cache);

        if (removed is null || added is null)
        {
            return "";
        }

        if (removed == 0 && added == 0)
        {
            return "=";
        }

        // similar to AheadBehindData
        return $"(+{added}-{removed})";
    }

    private static string GetGitKPath(string gitCommand)
    {
        // Git for Windows installs gitk in cmd even when git.exe is configured from bin.
        FileInfo git = new(PathUtil.GetProgramPath(gitCommand));
        DirectoryInfo directory = git.Directory ?? throw new InvalidOperationException(git.FullName);
        if (directory.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } root)
        {
            return Path.Join(root.FullName, "cmd", "gitk.exe");
        }

        return Path.Join(directory.FullName, "gitk.exe");
    }

    public void RunGitK()
    {
        if (!OperatingSystem.IsWindows())
        {
            new Executable("gitk", WorkingDir).Start(createWindow: true);
        }
        else
        {
            new Executable(GetGitKPath(AppSettings.GitCommand), WorkingDir).Start("--branches --tags --remotes");
        }
    }

    public void RunGui()
    {
        const string gui = "gui";

        if (!OperatingSystem.IsWindows())
        {
            _ = GitExecutable.Start(gui, createWindow: true);
        }
        else
        {
            _ = _executor.GitWindowsExecutable.Start(gui);
        }
    }

    public void RunMergeTool(string? fileName = "", string? customTool = null)
    {
        ThreadHelper.JoinableTaskFactory.Run(() => RunMergeToolAsync(fileName, customTool));
    }

    // TODO: Replace RunMergeTool with RunMergeToolAsync in all usages.
    private async Task RunMergeToolAsync(string? fileName, string? customTool)
    {
        await TaskScheduler.Default;

        // Use Windows Git if custom tool is selected as the list is native to the application.
        bool isWindowsGit = !string.IsNullOrWhiteSpace(customTool);
        bool useWslGit = isWindowsGit && IsWslRepo;
        string gui = (isWindowsGit && !useWslGit ? Git.GitVersion.Current : GitVersion).SupportGuiMergeTool ? "--gui" : string.Empty;
        GitArgumentBuilder args = new("mergetool")
        {
            { string.IsNullOrWhiteSpace(customTool), gui, $"--tool={customTool}" },
            "--",
            fileName.ToPosixPath().QuoteNE()
        };
        if (useWslGit)
        {
            AddWslToolCommand(args, "mergetool", customTool!);
        }

        using IProcess process = (isWindowsGit && !useWslGit ? _executor.GitWindowsExecutable : GitExecutable).Start(args, createWindow: true, throwOnErrorExit: false);
        await process.WaitForExitAsync();
    }

    public string Init(bool bare, bool shared)
    {
        GitArgumentBuilder args = new("init")
        {
            { bare, "--bare" },
            { shared, "--shared=all" }
        };

        // Note that the output contains the path to the repo for the Git executable.
        // This means that the WSL path is presented in WSL repos, not the Windows path (native to the app).
        string output = GitExecutable.GetOutput(args);

        WorkingDirGitDir = _executor.GetGitDirectory();
        return output;
    }

    public bool IsMerge(ObjectId objectId)
    {
        return GetParents(objectId).Count > 1;
    }

    public GitRevision GetRevision(ObjectId objectId = default, bool shortFormat = false, bool loadRefs = false)
    {
        GitRevision revision = new RevisionReader(this, allBodies: true).GetRevision(objectId.IsZero ? null! : objectId.ToString(), hasNotes: !shortFormat, throwOnError: true, cancellationToken: default)!;

        if (loadRefs)
        {
            revision.Refs = GetRefs(RefsFilter.NoFilter)
                .Where(r => r.ObjectId == revision.ObjectId)
                .ToList();
        }

        return revision;
    }

    public IReadOnlyList<ObjectId> GetParents(ObjectId objectId)
    {
        if (objectId.IsArtificial)
        {
            // For WorkTree could Index be returned, but for Index HEAD should be available anyway
            throw new InvalidOperationException(nameof(objectId));
        }

        GitArgumentBuilder args = new("rev-parse")
        {
            $"{objectId}^@".Quote()
        };
        return Array.ConvertAll(GitExecutable.Execute(args, cache: GitCommandCache)
            .StandardOutput
            .Split(Delimiters.NullAndLineFeed, StringSplitOptions.RemoveEmptyEntries),
            id => ObjectId.Parse(id));
    }

    public IReadOnlyList<GitRevision> GetParentRevisions(ObjectId objectId)
    {
        return GetParents(objectId)
            .Select(parent => GetRevision(parent, shortFormat: true))
            .ToList();
    }

    public string? ShowObject(ObjectId objectId, bool returnRaw)
    {
        string gitOutput = GitExecutable
            .GetOutput($"show {objectId}", cache: GitCommandCache, outputEncoding: LosslessEncoding);
        return returnRaw ? gitOutput : ReEncodeShowString(gitOutput);
    }

    public void DeleteTag(string tagName)
    {
        GitArgumentBuilder args = new("tag")
        {
            "-d",
            tagName.QuoteNE()
        };
        GitExecutable.RunCommand(args);
    }

    /// <summary>
    /// <para>
    /// Gets the current branch name. This is the branch whose ref will be updated to the next commit. When the repository is
    /// newly-initialized, this is a nonexistent ref whose name is set to the effective value of init.defaultbranch at the time
    /// of init (unless overridden with --initial-branch).
    /// </para>
    /// <para>
    /// If there is no current branch name (e.g. detached HEAD), this method returns an empty
    /// <see cref="string"/>.
    /// </para>
    /// </summary>
    public string GetCurrentBranchName()
    {
        GitArgumentBuilder args = new("branch") { "--show-current" };
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);

        result.ThrowIfErrorExit("Error retrieving current branch name");

        return result.StandardOutput.TrimEnd();
    }

    /// <summary>
    /// Gets the commit ID of the currently checked out commit.
    /// If the repo is bare, has no commits, detached head or is corrupt, a zero <see cref="ObjectId"/> is returned.
    /// </summary>
    public ObjectId GetCurrentCheckout()
        => GitExecutable.GetCurrentCheckout();

    public bool TryResolvePartialCommitId(string objectIdPrefix, out ObjectId objectId)
    {
        // If the prefix is already a full SHA1 then return immediately without invoking a git process.
        if (ObjectId.TryParse(objectIdPrefix, out objectId))
        {
            return true;
        }

        GitArgumentBuilder args = new("rev-parse")
        {
            "--verify",
            "--quiet",
            $"{objectIdPrefix}^{{commit}}".Quote()
        };
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);
        ReadOnlySpan<char> output = result.StandardOutput.AsSpan().Trim();

        if (output.StartsWith(objectIdPrefix) && ObjectId.TryParse(output, out objectId))
        {
            return true;
        }

        objectId = default;
        return false;
    }

    public async Task<(char Code, ObjectId CommitId)> GetSuperprojectCurrentCheckoutAsync()
    {
        if (string.IsNullOrEmpty(SuperprojectModule?.WorkingDir))
        {
            return (' ', default);
        }

        GitArgumentBuilder args = new("submodule")
        {
            "status",
            "--cached",
            SubmodulePath.Quote()
        };
        string output = await SuperprojectModule.GitExecutable.GetOutputAsync(args).ConfigureAwait(false);
        string[] lines = output.Split(Delimiters.LineFeed);

        if (lines.Length == 0)
        {
            return (' ', default);
        }

        string submodule = lines[0];

        if (submodule.Length < ObjectId.Sha1CharCount + 3
            || !ObjectId.TryParse(submodule, 1, out ObjectId commitId))
        {
            return (' ', default);
        }

        return (submodule[0], commitId);
    }

    public bool ExistsMergeCommit(string? startRev, string? endRev)
    {
        if (string.IsNullOrEmpty(startRev) || string.IsNullOrEmpty(endRev))
        {
            return false;
        }

        GitArgumentBuilder args = new($"rev-list")
        {
            "--parents",
            "--no-walk",
            "--min-parents=2",
            $"{startRev}..{endRev}".Quote(),
        };

        // Could fail if pulling interactively from remote where the specified branch does not exist
        string mergeCommitsOutput = GitExecutable.Execute(args, throwOnErrorExit: false).StandardOutput;
        return !string.IsNullOrWhiteSpace(mergeCommitsOutput);
    }

    public ISubmodulesConfigFile GetSubmodulesConfigFile() => new ConfigFile($"{WorkingDir}.gitmodules");

    public string? GetCurrentSubmoduleLocalPath()
    {
        if (SuperprojectModule is null)
        {
            return null;
        }

        DebugHelpers.Assert(WorkingDir.StartsWith(SuperprojectModule.WorkingDir), "Submodule working dir should start with super-project's working dir");

        return Path.GetDirectoryName(
            WorkingDir[SuperprojectModule.WorkingDir.Length..]).ToPosixPath();
    }

    public string GetSubmoduleFullPath(string? localPath)
    {
        if (localPath is null)
        {
            DebugHelpers.Fail("No path for submodule - incorrectly parsed status?");
            return "";
        }

        string dir = Path.Combine(WorkingDir, localPath.EnsureTrailingPathSeparator());
        return Path.GetFullPath(dir); // fix slashes
    }

    public IGitModule GetSubmodule(string? localPath)
    {
        return new GitModule(_executorProvider, GetSubmoduleFullPath(localPath));
    }

    IGitModule IGitModule.GetSubmodule(string? submoduleName)
    {
        return GetSubmodule(submoduleName);
    }

    public IEnumerable<IGitSubmoduleInfo?> GetSubmodulesInfo()
    {
        ISubmodulesConfigFile? configFile;
        try
        {
            configFile = GetSubmodulesConfigFile();
        }
        catch (GitConfigurationException)
        {
            // swallow any exceptions here, any config exceptions would have been shown to the user already
            configFile = null;
        }

        if (configFile is null)
        {
            yield return null;
        }

        GitArgumentBuilder args = new("submodule") { "status" };

        // `git submodule status` fails if .gitmodules does not map a gitlink recorded in the index,
        // e.g. when an entry lacks its "path" key. Do not let the dialog crash then, but still report
        // the well-configured submodules git listed before it failed. The others are only traced.
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);
        if (!result.ExitedSuccessfully)
        {
            Trace.WriteLine($"{nameof(GetSubmodulesInfo)}: git {args} failed with exit code {result.ExitCodeDisplay}, the list of submodules may be incomplete:\n{result.StandardError}");
        }

        LazyStringSplit lines = result.StandardOutput.LazySplit('\n');

        string? lastLine = null;

        foreach (string line in lines)
        {
            if (line == lastLine)
            {
                continue;
            }

            lastLine = line;

            if (TryParseSubmoduleInfo(line, out GitSubmoduleInfo? info))
            {
                yield return info;
            }
        }

        bool TryParseSubmoduleInfo(string s, [NotNullWhen(returnValue: true)] out GitSubmoduleInfo? info)
        {
            // Parse an output line from `git submodule status`. Lines have one of the following forms:
            //
            //  6f213088cf4343efe4c570d87659b5f87fc05a4b Externals/Git.hub (heads/master)
            // -ed1dbf01e32ffe6c0b84210183cc2ff6ca448717 Externals/NBug (heads/master)
            // +0daff15503915230aa9436c0fee6a95d5bf3273f Externals/conemu-inside (heads/master)
            // U6868f2b4a39fc894c44711c8903407da596acbf5 GitExtensionsDoc (heads/master)
            //
            // The first character of each line is a prefix with the following meanings:
            //
            // - ' ' if the submodule is initialised and has no changes
            // - '-' if the submodule is not initialized
            // - '+' if the currently checked out submodule commit does not match the SHA-1 found in the index of the containing repository
            // - 'U' if the submodule has merge conflicts
            //
            // Then we have:
            //
            // - the SHA-1 of the currently checked out commit of the submodule
            // - the submodule path
            // - the output of git describe for the SHA-1

            Match match = ShaRegex.Match(s);

            if (!match.Success)
            {
                info = default;
                return false;
            }

            char code = match.Groups["code"].ValueSpan[0];
            string localPath = match.Groups["path"].Value;
            string branch = match.Groups["branch"].Value;

            if (!ObjectId.TryParse(match.Groups["sha"].ValueSpan, out ObjectId currentCommitId))
            {
                info = default;
                return false;
            }

            Validates.NotNull(configFile);

            IConfigSection? configSection = configFile.ConfigSections.FirstOrDefault(section => section.GetValue("path").Trim() == localPath);

            Assumes.True(configSection is not null, $"`git submodule status` returned submodule \"{localPath}\" that was not found in .gitmodules");
            Assumes.True(configSection.SubSection is not null, $"Config section must have a non-null sub-section");

            string name = configSection.SubSection.Trim();
            string remotePath = configFile.GetPathValue($"submodule.{name}.url").Trim();

            info = new GitSubmoduleInfo(
                name, localPath, remotePath, currentCommitId, branch,
                isInitialized: code != '-',
                isUpToDate: code != '+');
            return true;
        }
    }

    public string GetSubmoduleSummary(string submodule)
    {
        GitArgumentBuilder args = new("submodule")
        {
            "summary",
            submodule
        };
        return GitExecutable.GetOutput(args);
    }

    /// <summary>
    /// Reset all changes to HEAD
    /// </summary>
    /// <param name="clean">Clean non ignored files.</param>
    /// <param name="onlyWorkTree">Reset only WorkTree files.</param>
    /// <returns><see langword="true"/> if executed.</returns>
    public bool ResetAllChanges(bool clean, bool onlyWorkTree = false)
    {
        if (onlyWorkTree)
        {
            GitArgumentBuilder args = new("checkout")
                {
                    "--",
                    "."
                };
            GitExecutable.GetOutput(args);
        }
        else
        {
            // Reset all changes.
            Reset(ResetMode.Hard);
        }

        if (clean)
        {
            Clean(CleanMode.OnlyNonIgnored, directories: true);
        }

        return true;
    }

    public void Reset(ResetMode mode, string? file = null)
    {
        GitExecutable.RunCommand(Commands.Reset(mode, commit: null, file));
    }

    /// <summary>
    /// Executes <c>checkout-index</c> ("reset") command which copies files from the index overwriting the working tree.
    /// </summary>
    /// <param name="files">List with (relative path) filenames.</param>
    /// <returns>stdout from Git.</returns>
    public string CheckoutIndexFiles(IReadOnlyList<string> files)
    {
        if (files?.Count is not > 0)
        {
            return string.Empty;
        }

        return GitExecutable.GetBatchOutput(new GitArgumentBuilder("checkout-index")
            {
                "--index",
                "--force",
                "--"
            }
            .BuildBatchArgumentsForFiles(files));
    }

    /// <summary>
    /// Reset changes to the selected files.
    /// </summary>
    /// <param name="resetId">Id to reset to, null for HEAD</param>
    /// <param name="selectedItems">Items to reset.</param>
    /// <param name="resetAndDelete">Delete new (and renamed) files.</param>
    /// <param name="fullPathResolver"><see cref="IFullPathResolver"/></param>
    /// <param name="output">Error messages from the reset.</param>
    /// <param name="progressAction">Action when unstaging files (to update a progress bar).</param>
    /// <returns><see langword="true"/> if successfully executed</returns>
    public bool ResetChanges(ObjectId resetId, IReadOnlyList<GitItemStatus> selectedItems, bool resetAndDelete, IFullPathResolver fullPathResolver, out StringBuilder output, Action<BatchProgressEventArgs>? progressAction = null)
    {
        if (resetId.IsArtificial && resetId != ObjectId.IndexId)
        {
            throw new InvalidOperationException(nameof(resetId));
        }

        // unstage first (to reset conflicts)
        if (resetId != ObjectId.IndexId)
        {
            Lazy<List<GitItemStatus>> initialStatus = new(() => [.. GetAllChangedFilesWithSubmodulesStatus()]);
            List<GitItemStatus> filesToUnstage = [];
            foreach (GitItemStatus item in selectedItems)
            {
                if (item.Staged == StagedStatus.Index)
                {
                    filesToUnstage.Add(item);
                }
                else if (initialStatus.Value.FirstOrDefault(i => i.Name == item.Name && i.Staged == StagedStatus.Index) is GitItemStatus gitStatus)
                {
                    filesToUnstage.Add(gitStatus);
                }
            }

            BatchUnstageFiles(filesToUnstage, progressAction);
        }

        List<string> filesInUse = [];
        List<string> filesToCheckout = [];
        List<string> filesToReset = [];
        List<string> filesCannotCheckout = [];
        HashSet<GitItemStatus> deletedItems = [];
        output = new();
        Lazy<List<GitItemStatus>> postUnstageStatus = new(() => [.. GetAllChangedFilesWithSubmodulesStatus()]);

        foreach (GitItemStatus item in selectedItems)
        {
            if (resetAndDelete && (DeletableItem(item)
                || (resetId != ObjectId.IndexId && postUnstageStatus.Value.Any(i => DeletableItem(i) && i.Name == item.Name))))
            {
                try
                {
                    string? path = fullPathResolver.Resolve(item.Name);
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                        deletedItems.Add(item);
                    }
                    else if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: true);
                        deletedItems.Add(item);
                    }
                }
                catch (IOException)
                {
                    filesInUse.Add(item.Name);
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            if (resetId == ObjectId.IndexId)
            {
                if (deletedItems.Contains(item) || !postUnstageStatus.Value.Any(i => i.Name == item.Name))
                {
                    // Already removed (for instance new file)
                    continue;
                }

                if (UnmergedIndex(item, postUnstageStatus))
                {
                    filesCannotCheckout.Add(item.Name);
                    continue;
                }

                filesToCheckout.Add(item.IsRenamed ? item.OldName! : item.Name);
            }
            else if (!item.IsNew && !postUnstageStatus.Value.Any(i => i.IsNew && i.Name == item.Name))
            {
                if (!resetId.IsZero || UnmergedNotIndex(item, postUnstageStatus))
                {
                    filesToCheckout.Add(item.IsRenamed ? item.OldName! : item.Name);
                }
                else
                {
                    // reset to head
                    filesToReset.Add(item.IsRenamed ? item.OldName! : item.Name);
                }
            }
        }

        output.Append(CheckoutIndexFiles(filesToReset));
        output.Append(CheckoutFiles(filesToCheckout, resetId, force: false));

        const char bullet = '\u2022';
        const char noBreakSpace = '\u00a0';
        string separator = $"{Environment.NewLine}{bullet}{noBreakSpace}";
        if (filesInUse.Count > 0)
        {
            output.Append($"The following files are currently in use and will not be reset:{separator}{string.Join(separator, filesInUse)}");
        }

        if (filesCannotCheckout.Count > 0)
        {
            output.Append($"The following files are unmerged and will not be reset:{separator}{string.Join(separator, filesCannotCheckout)}");
        }

        return true;

        static bool DeletableItem(GitItemStatus item) => item.IsNew || item.IsRenamed;

        // For normal commits: 'git-checkout <objectId> --' must be used for Unmerged but will not work on e.g. SkipWorktree.
        static bool UnmergedNotIndex(GitItemStatus item, Lazy<List<GitItemStatus>> status)
            => item.IsUnmerged && !status.Value.Any(i => !i.IsDeleted && !i.IsNew && i.Name == item.Name);

        // 'git-checkout --' must be used for Index (git-reset will copy HEAD to Index, git-restore from 2.25 could be used).
        // However, Unmerged (Conflict) files cannot be checked out to Index.
        static bool UnmergedIndex(GitItemStatus item, Lazy<List<GitItemStatus>> status)
            => status.Value.Any(i => (i.IsUnmerged || (i.IsNew && i.Staged == item.Staged)) && i.Name == item.Name) || !status.Value.Any(i => i.Name == item.Name);
    }

    /// <summary>
    /// Delete index.lock in the current working folder.
    /// </summary>
    /// <param name="includeSubmodules">
    ///     If <see langword="true"/> all submodules will be scanned for index.lock files and have them delete, if found.
    /// </param>
    /// <exception cref="FileDeleteException">Unable to delete specific index.lock.</exception>
    public void UnlockIndex(bool includeSubmodules)
    {
        _indexLockManager.UnlockIndex(includeSubmodules);
    }

    public string FormatPatch(string from, string to, string output, int? start = null)
    {
        return GitExecutable.GetOutput(
            new GitArgumentBuilder("format-patch")
            {
                "--find-renames",
                "--find-copies",
                "--break-rewrites",
                { start is not null, $"--start-number {start}" },
                { !string.IsNullOrEmpty(from), $"{from.Quote()}..{to.Quote()}", $"--root {to.Quote()}" },
                $"-o {GetPathForGitExecution(output).Quote()}"
            });
    }

    public string CheckoutFiles(IReadOnlyList<string> files, ObjectId objectId, bool force)
    {
        if (files.Count == 0 || (objectId.IsArtificial && objectId != ObjectId.IndexId))
        {
            return "";
        }

        // Reset to index has no objectId string
        string revStr;
        if (objectId == ObjectId.IndexId)
        {
            revStr = "";
        }
        else if (objectId.IsZero)
        {
            ObjectId headObjectId = RevParse("HEAD");
            if (headObjectId.IsZero)
            {
                throw new InvalidOperationException("Cannot checkout files because HEAD could not be resolved.");
            }

            revStr = headObjectId.ToString();
        }
        else
        {
            revStr = objectId.ToString();
        }

        // Run batch arguments to work around max command line length on Windows. Fix #6593
        // 3: double quotes + ' '
        // See https://referencesource.microsoft.com/#system/services/monitoring/system/diagnostics/Process.cs,1952
        return GitExecutable.RunBatchCommand(new GitArgumentBuilder("checkout")
            {
                { force, "--force" },
                revStr,
                "--"
            }
            .BuildBatchArgumentsForFiles(files))
            ?.StandardOutput ?? "";
    }

    public string RemoveFiles(IReadOnlyList<string> files, bool force)
    {
        if (files.Count == 0)
        {
            return "";
        }

        return GitExecutable.GetBatchOutput(
            new GitArgumentBuilder("rm")
            {
                { force, "--force" },
                "--"
            }
                .BuildBatchArgumentsForFiles(files));
    }

    public string GetPuttyKeyFileForRemote(string? remote)
    {
        if (string.IsNullOrEmpty(remote) ||
            string.IsNullOrEmpty(AppSettings.Pageant) ||
            !AppSettings.AutoStartPageant ||
            !GitSshHelpers.IsPlink)
        {
            return "";
        }

        return GetSetting($"remote.{remote}.puttykeyfile");
    }

    public ArgumentString FetchCmd(string? remote, string? remoteBranch, string? localBranch, bool? fetchTags = false, bool isUnshallow = false, bool pruneRemoteBranches = false, bool pruneRemoteBranchesAndTags = false)
    {
        return new GitArgumentBuilder("fetch", gitOptions: GetFetchOptions())
        {
            "--progress",
            {
                !string.IsNullOrEmpty(remote) || !string.IsNullOrEmpty(remoteBranch) || !string.IsNullOrEmpty(localBranch),
                GetFetchArgs(remote, remoteBranch, localBranch, fetchTags, isUnshallow, pruneRemoteBranches, pruneRemoteBranchesAndTags)
            }
        };
    }

    public ArgumentString PullCmd(string remote, string? remoteBranch, bool rebase, bool? fetchTags = false, bool isUnshallow = false)
    {
        return new GitArgumentBuilder("pull", gitOptions: GetFetchOptions())
        {
            { rebase, "--rebase" },
            "--progress",
            GetFetchArgs(remote, remoteBranch, null, fetchTags, isUnshallow)
        };
    }

    private ArgumentString GetFetchArgs(string? remote, string? remoteBranch, string? localBranch, bool? fetchTags, bool isUnshallow, bool pruneRemoteBranches = false, bool pruneRemoteBranchesAndTags = false)
    {
        // Remove spaces...
        remoteBranch = remoteBranch?.Replace(" ", "");
        localBranch = localBranch?.Replace(" ", "");

        string branchArguments = "";

        if (!string.IsNullOrEmpty(remoteBranch))
        {
            if (remoteBranch.StartsWith('+'))
            {
                remoteBranch = remoteBranch[1..];
            }

            branchArguments = "+" + FormatBranchName(remoteBranch);

            if (!string.IsNullOrEmpty(localBranch))
            {
                branchArguments += ":" + GitRefName.GetFullBranchName(localBranch);
            }
        }

        // TODO return ArgumentBuilder and add special case ArgumentBuilder.Add(ArgumentBuilder childBuilder)
        return new ArgumentBuilder
        {
            remote.ToPosixPath()?.Trim().Quote(),
            branchArguments,
            { fetchTags == true, "--tags" },
            { fetchTags == false, "--no-tags" },
            { isUnshallow, "--unshallow" },
            { pruneRemoteBranches || pruneRemoteBranchesAndTags, "--prune --force" },
            { pruneRemoteBranchesAndTags, "--prune-tags" },
        };
    }

    private ArgumentString GetFetchOptions()
    {
        return new ArgumentBuilder
        {
            { string.IsNullOrWhiteSpace(GetEffectiveSetting("fetch.parallel")), "-c fetch.parallel=0" },
            { string.IsNullOrWhiteSpace(GetEffectiveSetting("submodule.fetchjobs")), "-c submodule.fetchjobs=0" },
        };
    }

    public string GetRebaseDir()
    {
        string gitDirectory = _executor.GetGitDirectory();

        string rebaseMergeDir = gitDirectory + "rebase-merge" + Path.DirectorySeparatorChar;
        if (Directory.Exists(rebaseMergeDir))
        {
            return rebaseMergeDir;
        }

        string rebaseApplyDir = gitDirectory + "rebase-apply" + Path.DirectorySeparatorChar;
        if (Directory.Exists(rebaseApplyDir))
        {
            return rebaseApplyDir;
        }

        string rebaseDir = gitDirectory + "rebase" + Path.DirectorySeparatorChar;
        if (Directory.Exists(rebaseDir))
        {
            return rebaseDir;
        }

        return "";
    }

    public string ApplyPatch(string dir, ArgumentString arguments)
    {
        using IProcess process = GitExecutable.Start(arguments, createWindow: false, redirectInput: true, redirectOutput: true, SystemEncoding);
        string[] files = Directory.GetFiles(dir);

        if (files.Length == 0)
        {
            return "";
        }

        foreach (string file in files)
        {
            using FileStream fs = new(file, FileMode.Open);
            fs.CopyTo(process.StandardInput.BaseStream);
        }

        process.StandardInput.Close();
        process.WaitForExit();

        return process.StandardOutput.ReadToEnd().Trim();
    }

    #region Stage/Unstage

    public bool AssumeUnchangedFiles(IReadOnlyList<GitItemStatus> files, bool assumeUnchanged, out string allOutput)
    {
        files = files.Where(file => file.IsAssumeUnchanged != assumeUnchanged).ToList();

        if (files.Count == 0)
        {
            allOutput = "";
            return true;
        }

        ExecutionResult execution = GitExecutable.Execute(
            new GitArgumentBuilder("update-index")
            {
                { assumeUnchanged ? "--assume-unchanged" : "--no-assume-unchanged" },
                "--stdin"
            },
            inputWriter =>
            {
                foreach (GitItemStatus file in files)
                {
                    UpdateIndex(inputWriter, file.Name);
                }
            },
            SystemEncoding,
            throwOnErrorExit: false);

        allOutput = execution.AllOutput;
        return execution.ExitedSuccessfully;
    }

    public bool SkipWorktreeFiles(IReadOnlyList<GitItemStatus> files, bool skipWorktree, out string allOutput)
    {
        files = files.Where(file => file.IsSkipWorktree != skipWorktree).ToList();

        if (files.Count == 0)
        {
            allOutput = "";
            return true;
        }

        ExecutionResult execution = GitExecutable.Execute(
            new GitArgumentBuilder("update-index")
            {
                { skipWorktree ? "--skip-worktree" : "--no-skip-worktree" },
                "--stdin"
            },
            inputWriter =>
            {
                foreach (GitItemStatus file in files)
                {
                    UpdateIndex(inputWriter, file.Name);
                }
            },
            SystemEncoding);

        allOutput = execution.AllOutput;
        return execution.ExitedSuccessfully;
    }

    /// <summary>
    /// Stage files from worktree to index.
    /// </summary>
    /// <param name="files">The files to set the status for.</param>
    /// <param name="allOutput">stdout and stderr output.</param>
    /// <returns><see langword="true"/> if no errors occurred; otherwise, <see langword="false"/>.</returns>
    public bool StageFiles(IReadOnlyList<GitItemStatus> files, out string allOutput)
    {
        bool wereErrors = false;

        if (files.Count == 0)
        {
            allOutput = "";
            return !wereErrors;
        }

        StringBuilder output = new();
        List<GitItemStatus> nonDeletedFiles = [.. files.Where(file => !file.IsDeleted)];
        List<GitItemStatus> deletedFiles = [.. files.Where(file => file.IsDeleted)];

        if (nonDeletedFiles.Count != 0)
        {
            ExecutionResult execution = GitExecutable.Execute(
                UpdateIndexCmd(AppSettings.ShowErrorsWhenStagingFiles),
                inputWriter =>
                {
                    foreach (GitItemStatus file in nonDeletedFiles)
                    {
                        UpdateIndex(inputWriter, file.Name.TrimEnd('/'));
                    }
                },
                SystemEncoding,
                throwOnErrorExit: false);

            wereErrors |= !execution.ExitedSuccessfully;
            output.AppendLine(execution.AllOutput);
        }

        if (deletedFiles.Count != 0)
        {
            ExecutionResult execution = GitExecutable.Execute(
                new GitArgumentBuilder("update-index")
                {
                    "--remove",
                    "--stdin"
                },
                inputWriter =>
                {
                    foreach (GitItemStatus file in deletedFiles)
                    {
                        UpdateIndex(inputWriter, file.Name);
                    }
                },
                SystemEncoding,
                throwOnErrorExit: false);

            wereErrors |= !execution.ExitedSuccessfully;
            output.Append(execution.AllOutput);
        }

        allOutput = output.ToString();
        return !wereErrors;
    }

    public void StageFile(string file)
    {
        GitExecutable.RunCommand(
            new GitArgumentBuilder("update-index")
            {
                "--add",
                file.ToPosixPath().Quote()
            });
    }

    /// <summary>
    /// Unstage files from index to worktree.
    /// </summary>
    /// <param name="files">The files to set the status for.</param>
    /// <param name="allOutput">stdout and stderr output.</param>
    /// <returns><see langword="true"/> if no errors occurred; otherwise, <see langword="false"/>.</returns>
    public bool UnstageFiles(IReadOnlyList<GitItemStatus> files, out string allOutput)
    {
        bool wereErrors = false;

        if (files.Count == 0)
        {
            allOutput = "";
            return !wereErrors;
        }

        StringBuilder output = new();
        List<GitItemStatus> nonNewFiles = [.. files.Where(file => !file.IsDeleted)];
        List<GitItemStatus> newFiles = [.. files.Where(file => file.IsDeleted)];

        if (nonNewFiles.Count != 0)
        {
            GitArgumentBuilder sb = new("reset") { "--" };
            foreach (GitItemStatus file in nonNewFiles)
            {
                sb.Add(file.Name.ToPosixPath().QuoteNE());
            }

            ExecutionResult execution = GitExecutable.Execute(sb);

            output.AppendLine(execution.AllOutput);
        }

        if (newFiles.Count != 0)
        {
            ExecutionResult execution = GitExecutable.Execute(
            new GitArgumentBuilder("update-index")
            {
                "--force-remove",
                "--stdin"
            },
            inputWriter =>
            {
                foreach (GitItemStatus file in newFiles)
                {
                    UpdateIndex(inputWriter, file.Name);
                }
            },
            SystemEncoding);

            output.Append(execution.AllOutput);
        }

        allOutput = output.ToString();
        return !wereErrors;
    }

    public bool BatchUnstageFiles(IEnumerable<GitItemStatus> files, Action<BatchProgressEventArgs>? progressCallback = null)
    {
        List<GitItemStatus> filesToUnstage = [];
        List<string> filesToRemove = [];
        bool shouldRescanChanges = false;
        foreach (GitItemStatus item in files)
        {
            if (!item.IsNew)
            {
                Assumes.True(item.Name is not null, "Item must have a name");

                filesToRemove.Add(item.Name);

                if (item.IsRenamed)
                {
                    Assumes.True(item.OldName is not null, "Renamed item must have an old name");
                    filesToRemove.Add(item.OldName);
                }

                if (item.IsDeleted)
                {
                    shouldRescanChanges = true;
                }
            }
            else
            {
                filesToUnstage.Add(item);
            }
        }

        if (filesToRemove.Count > 0)
        {
            ArgumentString args = Commands.Reset(ResetMode.ResetIndex, "HEAD", quiet: progressCallback is null);
            GitExecutable.RunBatchCommand(new ArgumentBuilder() { args }
                .BuildBatchArgumentsForFiles(filesToRemove),
                progressCallback);
        }

        UnstageFiles(filesToUnstage, out _);

        return shouldRescanChanges;
    }

    public async Task<bool> AddInteractiveAsync(GitItemStatus file)
    {
        GitArgumentBuilder args = new("add")
        {
            "--patch",
            file.Name.Quote()
        };

        using IProcess process = GitExecutable.Start(args, createWindow: true);
        return await process.WaitForExitAsync() == 0;
    }

    public async Task<bool> ResetInteractiveAsync(GitItemStatus file)
    {
        GitArgumentBuilder args = new("checkout")
        {
            "-p",
            file.Name.Quote()
        };

        using IProcess process = GitExecutable.Start(args, createWindow: true);
        return await process.WaitForExitAsync() == 0;
    }

    private static void UpdateIndex(StreamWriter inputWriter, string? filename)
    {
        byte[] bytes = EncodingHelper.ConvertTo(
            SystemEncoding,
            $"\"{filename.ToPosixPath()}\"{inputWriter.NewLine}");

        inputWriter.BaseStream.Write(bytes, 0, bytes.Length);
    }

    private static GitArgumentBuilder UpdateIndexCmd(bool showErrorsWhenStagingFiles)
    {
        return new GitArgumentBuilder("update-index", gitOptions:
                        showErrorsWhenStagingFiles
                            ? default
                            : (ArgumentString)"-c core.safecrlf=false")
                {
                    "--add",
                    "--stdin"
                };
    }

    #endregion

    public bool InTheMiddleOfBisect()
    {
        return File.Exists(Path.Join(_executor.GetGitDirectory(), "BISECT_START"));
    }

    public bool InTheMiddleOfRebase() => InTheMiddleOfGitOperation("applying");

    public bool InTheMiddleOfPatch() => InTheMiddleOfGitOperation("rebasing");

    private bool InTheMiddleOfGitOperation(string filename)
    {
        string rebaseDir = GetRebaseDir();
        return !File.Exists(rebaseDir + filename) && Directory.Exists(rebaseDir);
    }

    public bool InTheMiddleOfMerge()
    {
        return File.Exists(Path.Join(_executor.GetGitDirectory(), "MERGE_HEAD"));
    }

    public bool InTheMiddleOfAction()
    {
        return InTheMiddleOfConflictedMerge() || InTheMiddleOfRebase();
    }

    public void RemoveConfigSection(string section, string? subsection)
    {
        GitExecutable.RemoveConfigSection(GitSettingLevel.Local, section, subsection);
        InvalidateGitSettings();
    }

    public string RemoveRemote(string remoteName)
    {
        GitArgumentBuilder args = new("remote")
        {
            "rm",
            remoteName.QuoteNE()
        };
        string output = GitExecutable.GetOutput(args);
        InvalidateGitSettings();
        return output;
    }

    public string RenameRemote(string remoteName, string newName)
    {
        GitArgumentBuilder args = new("remote")
        {
            "rename",
            remoteName.QuoteNE(),
            newName.QuoteNE()
        };
        string output = GitExecutable.GetOutput(args);
        InvalidateGitSettings();
        return output;
    }

    public string AddRemote(string? name, string? path)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "Please enter a name.";
        }

        GitArgumentBuilder args = new("remote")
        {
            "add",
            name.Quote(),
            GetPathForGitExecution(path).QuoteNE()
        };
        string output = GitExecutable.GetOutput(args);
        InvalidateGitSettings();
        return output;
    }

    public IReadOnlyList<string> GetRemoteNames()
    {
        ExecutionResult result = GitExecutable.Execute("remote", throwOnErrorExit: false);
        if (!result.ExitedSuccessfully)
        {
            Trace.WriteLine($"Failed to get remotes: {result.AllOutput}");
            return [];
        }

        return result.StandardOutput
            .LazySplit('\n', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }

    public async Task<IReadOnlyList<Remote>> GetRemotesAsync()
    {
        ExecutionResult result = await GitExecutable.ExecuteAsync(new GitArgumentBuilder("remote") { "-v" }, throwOnErrorExit: false);
        if (!result.ExitedSuccessfully)
        {
            Trace.WriteLine($"Failed to get remotes: {result.AllOutput}");
            return [];
        }

        return ParseRemotes(result);

        IReadOnlyList<Remote> ParseRemotes(ExecutionResult result)
        {
            IEnumerable<string> lines = result.StandardOutput.LazySplit('\n', StringSplitOptions.RemoveEmptyEntries);
            List<Remote> remotes = [];

            // See tests for explanation of the format

            using IEnumerator<string> enumerator = lines.GetEnumerator();
            while (enumerator.MoveNext())
            {
                string remoteLine = enumerator.Current;
                Match remoteMatch = RemoteVerboseLineRegex.Match(remoteLine);
                if (!remoteMatch.Success
                    || (remoteMatch.Groups["direction"].ValueSpan is not "fetch"
                       && remoteMatch.Groups["direction"].ValueSpan is not "push"))
                {
                    // Ignore malformed and unknown entries
                    continue;
                }

                string name = remoteMatch.Groups["name"].Value;
                string remoteUrl = remoteMatch.Groups["url"].Value;
                if (PathUtil.IsLocalFile(remoteUrl))
                {
                    remoteUrl = GetWindowsPath(remoteUrl).ToPosixPath();
                }

                if (remoteMatch.Groups["direction"].ValueSpan is "push")
                {
                    if (remotes.Count <= 0 || name != remotes[^1].Name)
                    {
                        throw new Exception("Unable to update remote pushurl for command output: " + remoteLine);
                    }

                    remotes[^1].PushUrls.Add(remoteUrl);
                    continue;
                }

                if (!enumerator.MoveNext())
                {
                    throw new Exception("Remote URLs should appear in pairs, no pushurl for fetch: " + remoteLine);
                }

                string pushLine = enumerator.Current;
                Match pushMatch = RemoteVerboseLineRegex.Match(pushLine);
                if (!pushMatch.Success || pushMatch.Groups["direction"].ValueSpan is not "push")
                {
                    throw new Exception("Unable to parse git remote push URL line: " + pushLine);
                }

                string pushUrl = pushMatch.Groups["url"].Value;
                if (PathUtil.IsLocalFile(pushUrl))
                {
                    pushUrl = GetWindowsPath(pushUrl).ToPosixPath();
                }

                if (name != pushMatch.Groups["name"].Value)
                {
                    throw new Exception("Fetch and push remote names must match: " +
                        remoteLine + ", " + pushLine);
                }

                remotes.Add(new Remote(name, remoteUrl, pushUrl));
            }

            return remotes;
        }
    }

    public FrozenDictionary<string, Color> GetRemoteColors()
    {
        if (_remoteColors is { } remoteColors)
        {
            return remoteColors;
        }

        // Do not hold the lock while git commands are run, other threads need it to initialize the settings.
        // Concurrent callers may load the colors twice, the result is the same.
        int version = Volatile.Read(ref _remoteColorsVersion);
        remoteColors = new ConfigFileRemoteSettingsManager(getModule: () => this)
            .LoadRemotes(loadDisabled: false)
            .Where(r => !string.IsNullOrEmpty(r.Color) && !string.IsNullOrEmpty(r.Name))
            .ToFrozenDictionary(r => r.Name!, r => ColorTranslator.FromHtml(r.Color!), StringComparer.Ordinal);

        lock (_lock)
        {
            // The colors may be outdated if they have been reset while they were loaded
            if (version == _remoteColorsVersion)
            {
                _remoteColors = remoteColors;
            }

            return remoteColors;
        }
    }

    public void ResetRemoteColors()
    {
        lock (_lock)
        {
            _remoteColors = null;
            _remoteColorsVersion++;
        }
    }

    public IEnumerable<string> GetSettings(string setting) => LocalGitConfigSettings.GetValues(setting);

    public string GetSetting(string setting) => GetEffectiveSetting(setting);

    public string GetEffectiveSetting(string setting, string defaultValue = "") => EffectiveGitConfigSettings.GetValue(setting) ?? defaultValue;
    public T? GetEffectiveSetting<T>(string setting) where T : struct => EffectiveGitConfigSettings.GetValue<T>(setting);

    public void UnsetSetting(string setting)
    {
        SetGitSetting(GitSettingLevel.Local, setting, value: null);
    }

    public void SetSetting(string setting, string value, bool append = false)
    {
        SetGitSetting(GitSettingLevel.Local, setting, value, append);
    }

    internal GitArgumentBuilder GetStashesCmd(bool noLocks)
    {
        return new GitArgumentBuilder("stash", gitOptions: noLocks ? (ArgumentString)"--no-optional-locks" : default)
            { "list" };
    }

    public IReadOnlyList<GitStash> GetStashes(bool noLocks = false)
    {
        GitArgumentBuilder args = GetStashesCmd(noLocks);
        string[] lines = GitExecutable.GetOutput(args).Split(Delimiters.LineFeed);

        List<GitStash> stashes = new(lines.Length);

        foreach (string line in lines)
        {
            if (GitStash.TryParse(line, out GitStash? stash))
            {
                stashes.Add(stash);
            }
        }

        return stashes;
    }

    /// <summary>
    /// Returns the list of git worktrees for this repository by parsing
    /// the output of <c>git worktree list --porcelain -z</c>.
    /// </summary>
    public IReadOnlyList<GitWorktree> GetWorktrees()
    {
        GitArgumentBuilder args = new("worktree")
        {
            "list",
            "--porcelain",
            { GitVersion.SupportWorktreeZ, "-z" },
        };

        string output = GitExecutable.GetOutput(args);

        // Note: -z for separator is not configurable before Git 2.36 so paths with \n will fail
        // Just ignore this case, require Git update (no user feedback other than NBug).
        char separator = GitVersion.SupportWorktreeZ ? '\0' : '\n';

        return ParseWorktrees(output, separator);
    }

    private List<GitWorktree> ParseWorktrees(string output, char separator)
    {
        // Parse all records first, then check existence in parallel: a single dead UNC path
        // must not serialize N blocking Directory.Exists probes (see #13059).
        List<GitWorktree> worktrees = [];

        string? path = null;
        string? sha1 = null;
        string? branch = null;
        GitWorktreeHeadType headType = GitWorktreeHeadType.Branch;
        bool isLocked = false;
        string? lockReason = null;
        string? prunableReason = null;

        foreach (string field in output.LazySplit(separator))
        {
            // Double \0 (empty field) marks the boundary between worktree records
            if (field.Length == 0)
            {
                AddWorktree();

                path = null;
                sha1 = null;
                branch = null;
                headType = GitWorktreeHeadType.Branch;
                isLocked = false;
                lockReason = null;
                prunableReason = null;
                continue;
            }

            int spaceIndex = field.IndexOf(' ');
            ReadOnlySpan<char> key = spaceIndex >= 0 ? field.AsSpan(0, spaceIndex) : field;
            string value = spaceIndex >= 0 ? field[(spaceIndex + 1)..] : "";
            switch (key)
            {
                case "worktree":
                    path = value;
                    break;
                case "HEAD":
                    sha1 = value;
                    break;
                case "branch":
                    branch = value.RemovePrefix(GitRefName.RefsHeadsPrefix);
                    break;
                case "bare":
                    headType = GitWorktreeHeadType.Bare;
                    break;
                case "detached":
                    headType = GitWorktreeHeadType.Detached;
                    break;

                // "locked" and "prunable" are followed by their reason, if any (git 2.31+).
                case "locked":
                    isLocked = true;
                    lockReason = value.Length > 0 ? value : null;
                    break;
                case "prunable":
                    prunableReason = value;
                    break;
            }
        }

        AddWorktree();

        bool[] exists = PathUtil.CheckExistsInParallel(worktrees.Select(worktree => worktree.Path), Directory.Exists);
        for (int i = 0; i < worktrees.Count; i++)
        {
            worktrees[i] = worktrees[i] with { IsDeleted = !exists[i] };
        }

        return worktrees;

        void AddWorktree()
        {
            if (path is null)
            {
                return;
            }

            // IsDeleted is set by the parallel existence check once all records are parsed.
            worktrees.Add(new GitWorktree(GetWindowsPath(path), headType, sha1, branch, IsDeleted: false)
            {
                IsMain = worktrees.Count == 0,
                IsLocked = isLocked,
                LockReason = lockReason,
                IsPrunable = prunableReason is not null,
                PrunableReason = prunableReason
            });
        }
    }

    public async Task<ExecutionResult> GetSingleDifftoolAsync(
        ObjectId firstId,
        ObjectId secondId,
        string? fileName,
        string? oldFileName,
        ArgumentString extraDiffArguments,
        bool cacheResult,
        string extraCacheKey,
        bool isTracked,
        bool useGitColoring,
        CancellationToken cancellationToken)
    {
        // fix refs slashes
        fileName = fileName.ToPosixPath();
        oldFileName = oldFileName.ToPosixPath();
        string? firstRevision = firstId.IsZero ? null : firstId.ToString();
        string? secondRevision = secondId.IsZero ? null : secondId.ToString();

        string? diffOptions = _revisionDiffProvider.Get(firstRevision, secondRevision, fileName, oldFileName, isTracked);

        GitArgumentBuilder args = new("difftool", commandConfiguration: null, "--no-pager")
        {
            "--find-renames",
            "--find-copies",
            "-y",
            extraDiffArguments,
            diffOptions
        };

        CommandCache? cache = cacheResult
                    && !string.IsNullOrEmpty(secondRevision)
                    && !string.IsNullOrEmpty(firstRevision)
                    && !secondRevision.IsArtificial()
                    && !firstRevision.IsArtificial()
            ? GitCommandCache
            : null;

        ExecutionResult result = await GitExecutable.ExecuteAsync(
            args,
            writeInput: null,
            outputEncoding: LosslessEncoding,
            cache: cache,
            extraCacheKey,
            stripAnsiEscapeCodes: !useGitColoring,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);

        return result;
    }

    public async Task<(Patch? Patch, string? ErrorMessage)> GetSingleDiffAsync(
        ObjectId firstId,
        ObjectId secondId,
        string? fileName,
        string? oldFileName,
        string extraDiffArguments,
        Encoding encoding,
        bool cacheResult,
        bool isTracked,
        bool useGitColoring,
        IGitCommandConfiguration commandConfiguration,
        CancellationToken cancellationToken)
    {
        // fix refs slashes
        fileName = fileName.ToPosixPath();
        oldFileName = oldFileName.ToPosixPath();
        string? firstRevision = firstId.IsZero ? null : firstId.ToString();
        string? secondRevision = secondId.IsZero ? null : secondId.ToString();

        string? diffOptions = _revisionDiffProvider.Get(firstRevision, secondRevision, fileName, oldFileName, isTracked);

        GitArgumentBuilder args = new("diff", commandConfiguration)
        {
            "--no-ext-diff",
            "--find-renames",
            "--find-copies",
            { useGitColoring, "--color=always" },
            { AppSettings.UseHistogramDiffAlgorithm, "--histogram" },
            extraDiffArguments,
            diffOptions
        };

        CommandCache? cache = cacheResult &&
                    !string.IsNullOrEmpty(secondRevision) &&
                    !string.IsNullOrEmpty(firstRevision) &&
                    !secondRevision.IsArtificial() &&
                    !firstRevision.IsArtificial()
            ? GitCommandCache
            : null;

        ExecutionResult result = await GitExecutable.ExecuteAsync(
            args,
            cache: cache,
            outputEncoding: LosslessEncoding,
            stripAnsiEscapeCodes: !useGitColoring,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);
        if (!result.ExitedSuccessfully)
        {
            return (Patch: null, ErrorMessage: $"{result.StandardError}{Environment.NewLine}Git command (exit code: {result.ExitCodeDisplay}): {args}{Environment.NewLine}");
        }

        string patch = result.StandardOutput;
        IReadOnlyList<Patch> patches = PatchProcessor.CreatePatchesFromString(patch, new Lazy<Encoding>(() => encoding)).ToList();

        return (Patch: GetPatch(patches, fileName, oldFileName), ErrorMessage: null);
    }

    public async Task<ExecutionResult> GetRangeDiffAsync(
        ObjectId firstId,
        ObjectId secondId,
        ObjectId firstBase,
        ObjectId secondBase,
        string extraDiffArguments,
        string? pathFilter,
        bool useGitColoring,
        IGitCommandConfiguration commandConfiguration,
        CancellationToken cancellationToken)
    {
        // range-diff is not possible for artificial commits, use HEAD
        string first = firstId.IsArtificial ? "HEAD" : firstId.ToString();
        string second = secondId.IsArtificial ? "HEAD" : secondId.ToString();

        if (firstBase.IsArtificial || secondBase.IsArtificial)
        {
            throw new ArgumentException($"Cannot get range diff for artificial commit base of A: {firstBase} or base of B: {secondBase}.");
        }

        // Supported since Git 2.19 (checks when adding the command)
        GitArgumentBuilder args = new("range-diff", commandConfiguration)
        {
            "--find-renames",
            "--find-copies",
            { AppSettings.UseHistogramDiffAlgorithm, "--histogram" },
            { useGitColoring, "--color=always" },
            extraDiffArguments,
            { firstBase.IsZero || secondBase.IsZero,  $"{first}...{second}", $"{firstBase}..{first} {secondBase}..{second}" },
            { GitVersion.SupportRangeDiffPath && !string.IsNullOrWhiteSpace(pathFilter), "--" },
            { GitVersion.SupportRangeDiffPath && !string.IsNullOrWhiteSpace(pathFilter), pathFilter }
        };

        ExecutionResult result = await GitExecutable.ExecuteAsync(
            args,
            cache: GitCommandCache,
            outputEncoding: LosslessEncoding,
            stripAnsiEscapeCodes: !useGitColoring,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);

        return result;
    }

    private static Patch? GetPatch(IReadOnlyList<Patch> patches, string? fileName, string? oldFileName)
    {
        foreach (Patch patch in patches)
        {
            if (fileName == patch.FileNameB && (fileName == patch.FileNameA || oldFileName == patch.FileNameA))
            {
                return patch;
            }
        }

        return patches.Count != 0
            ? patches[^1]
            : null;
    }

    public string GetStatusText(bool untracked)
    {
        return GitExecutable.GetOutput(new GitArgumentBuilder("status")
        {
            "-s",
            { untracked, "-u" }
        });
    }

    private ExecutionResult GetGrepFiles(ObjectId objectId, string grepString, bool applyAppSettings, CancellationToken cancellationToken = default)
    {
        bool noCache = objectId.IsArtificial;

        return GitExecutable.Execute(
            new GitArgumentBuilder("grep")
            {
                "--files-with-matches",
                "-z",
                { applyAppSettings, AppSettings.GitGrepUserArguments },
                { applyAppSettings && AppSettings.GitGrepIgnoreCase, "--ignore-case" },
                { applyAppSettings && AppSettings.GitGrepMatchWholeWord, "--word-regexp" },
                grepString,
                !objectId.IsArtificial ? objectId.ToString() : objectId == ObjectId.IndexId ? "--cached" : "",
                "--"
            },
            cache: noCache ? null : GitCommandCache,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);
    }

    public IReadOnlyList<GitItemStatus> GetGrepFilesStatus(ObjectId objectId, string grepString, bool applyAppSettings, CancellationToken cancellationToken)
    {
        List<GitItemStatus> result = [];
        ExecutionResult exec = GetGrepFiles(objectId, grepString, applyAppSettings, cancellationToken);
        if (!exec.ExitedSuccessfully)
        {
            // Cannot see difference from error and no matches
            return [];
        }

        foreach (string file in exec.StandardOutput.LazySplit('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int startIndex = file.IndexOf(':') + 1;
            result.Add(new GitItemStatus(file[startIndex..])
            {
                GrepString = grepString,

                // Assume this file is handled by Git, may not be entirely correct for worktree
                IsTracked = true
            });
        }

        return result;
    }

    public async Task<ExecutionResult> GetGrepFileAsync(
        ObjectId objectId,
        string fileName,
        ArgumentString extraArgs,
        string grepString,
        bool useGitColoring,
        bool showFunctionName,
        IGitCommandConfiguration commandConfiguration,
        Encoding encoding,
        CancellationToken cancellationToken)
    {
        bool noCache = objectId.IsArtificial;

        GitArgumentBuilder args = new("grep", commandConfiguration: commandConfiguration)
        {
            "--line-number",
            { showFunctionName, "--show-function" },
            { !useGitColoring, "--column" },
            { useGitColoring, "--color=always" },
            extraArgs,
            AppSettings.GitGrepUserArguments,
            { AppSettings.GitGrepIgnoreCase, "--ignore-case" },
            { AppSettings.GitGrepMatchWholeWord, "--word-regexp" },
            grepString,
            !objectId.IsArtificial ? objectId.ToString() : objectId == ObjectId.IndexId ? "--cached" : "",
            "--",
            fileName.Quote()
        };

        return await GitExecutable.ExecuteAsync(
            args,
            outputEncoding: encoding,
            cache: noCache ? null : GitCommandCache,
            throwOnErrorExit: false,
            stripAnsiEscapeCodes: !useGitColoring,
            cancellationToken: cancellationToken);
    }

    public ExecutionResult GetDiffFiles(string? firstRevision, string? secondRevision, bool noCache = false, bool rawParsable = false, CancellationToken cancellationToken = default)
    {
        noCache = noCache || firstRevision.IsArtificial() || secondRevision.IsArtificial();

        // It is possible that a commit does not exist, should not raise an error to the user:
        // * Create a commit in a submodule, do not push
        // * Commit submodule changes
        // * Open the repo in a worktree clone
        // * Checkout the commit
        // * Select the submodule in the diff tab
        // This should not raise a popup to the user, but describe the error message
        return GitExecutable.Execute(
            new GitArgumentBuilder("diff")
            {
                "--no-ext-diff",
                "--find-renames",
                "--find-copies",
                { rawParsable, "--raw", "--name-status" },
                { rawParsable, "-z" },
                _revisionDiffProvider.Get(firstRevision, secondRevision)
            },
            cache: noCache ? null : GitCommandCache,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);
    }

    public IReadOnlyList<GitItemStatus> GetDiffFilesWithSubmodulesStatus(ObjectId firstId,
        ObjectId secondId,
        ObjectId parentToSecond,
        bool excludeSkipWorktreeFiles,
        UntrackedFilesMode untrackedFilesMode,
        CancellationToken cancellationToken)
    {
        StagedStatus stagedStatus = GetStagedStatus(firstId, secondId, parentToSecond);
        IReadOnlyList<GitItemStatus> status = GetDiffFilesWithUntracked(firstId.IsZero ? null : firstId.ToString(), secondId.IsZero ? null : secondId.ToString(), stagedStatus, excludeSkipWorktreeFiles, untrackedFilesMode, cancellationToken: cancellationToken);
        GetSubmoduleDiffStatus(status, firstId, secondId, cancellationToken);
        return status;
    }

    /// <summary>
    /// If possible, find if files in a diff are index or worktree.
    /// </summary>
    /// <param name="firstId">from objectId string.</param>
    /// <param name="secondId">to objectId.</param>
    /// <param name="parentToSecond">The parent for the second objectId.</param>
    /// <remarks>Git revisions are required to determine if <see cref="StagedStatus"/> allows stage/unstage.</remarks>
    public static StagedStatus GetStagedStatus(ObjectId firstId, ObjectId secondId, ObjectId parentToSecond)
    {
        StagedStatus staged;
        if (firstId == ObjectId.IndexId && secondId == ObjectId.WorkTreeId)
        {
            staged = StagedStatus.WorkTree;
        }
        else if (firstId == parentToSecond && secondId == ObjectId.IndexId)
        {
            staged = StagedStatus.Index;
        }
        else if (!firstId.IsZeroOrArtificial && !secondId.IsZeroOrArtificial)
        {
            // This cannot be a worktree/index file
            staged = StagedStatus.None;
        }
        else
        {
            staged = StagedStatus.Unknown;
        }

        return staged;
    }

    public IReadOnlyList<GitItemStatus> GetDiffFilesWithUntracked(string? firstRevision,
        string? secondRevision,
        StagedStatus stagedStatus,
        bool excludeSkipWorktreeFiles = true,
        UntrackedFilesMode untrackedFilesMode = UntrackedFilesMode.Default,
        bool noCache = false,
        CancellationToken cancellationToken = default)
    {
        if (stagedStatus is StagedStatus.WorkTree or StagedStatus.Index)
        {
            IReadOnlyList<GitItemStatus> status = GetAllChangedFilesWithSubmodulesStatus(excludeIgnoredFiles: true, excludeAssumeUnchangedFiles: true, excludeSkipWorktreeFiles, untrackedFilesMode, cancellationToken);
            return status.Where(x => x.Staged == stagedStatus || x.IsStatusOnly).ToList();
        }

        ExecutionResult exec = GetDiffFiles(firstRevision, secondRevision, noCache: noCache, rawParsable: true, cancellationToken);
        List<GitItemStatus> result = GetDiffChangedFilesFromString(exec.StandardOutput, stagedStatus);
        if (!exec.ExitedSuccessfully)
        {
            result.Add(createErrorGitItemStatus(exec.StandardError));
        }

        if (firstRevision == GitRevision.WorkTreeGuid || secondRevision == GitRevision.WorkTreeGuid)
        {
            // For worktree the untracked must be added too
            // Note that this may add a second GitError, this is a separate Git command
            GitItemStatus[] files = [.. GetAllChangedFilesWithSubmodulesStatus(cancellationToken: cancellationToken).Where(x =>
                ((x.Staged == StagedStatus.WorkTree && x.IsNew) || x.IsStatusOnly))];
            if (firstRevision == GitRevision.WorkTreeGuid)
            {
                // The file is seen as "deleted" in 'to' objectId
                foreach (GitItemStatus item in files)
                {
                    item.IsNew = false;
                    item.IsDeleted = true;
                    result.Add(item);
                }
            }
            else
            {
                result.AddRange(files);
            }
        }

        return result;
    }

    public IReadOnlyList<GitItemStatus> GetStashDiffFiles(string stashName)
    {
        List<GitItemStatus> resultCollection = [.. GetDiffFilesWithUntracked(stashName + "^", stashName, StagedStatus.None, noCache: true)];

        // add - optionally stashed - untracked files
        GitArgumentBuilder args = new("log")
        {
            $"{stashName}^3".Quote(),
            "--pretty=format:\"%T\"",
            "--max-count=1"
        };
        ExecutionResult executionResult = GitExecutable.Execute(args, throwOnErrorExit: false);
        if (executionResult.ExitedSuccessfully && ObjectId.TryParse(executionResult.StandardOutput, out ObjectId treeId))
        {
            IEnumerable<GitItemStatus> files = GetTreeFiles(treeId, full: true)
                .Select(i =>
                {
                    i.IsNew = true;
                    return i;
                });

            resultCollection.AddRange(files);
        }

        return resultCollection;
    }

    public IReadOnlyList<GitItemStatus> GetTreeFiles(ObjectId commitId, bool full, CancellationToken cancellationToken = default)
        => GetTree(commitId, full, cancellationToken: cancellationToken)
            .Select(file => new GitItemStatus(file.Name)
            {
                // IsTracked is always true, only tracked are reported
                // (all with TreeId are tracked)
                // TreeId for worktree reflects Index, just for reference
                // New/Changed/Deleted are are just set
                IsTracked = true,
                IsNew = false,
                IsChanged = false,
                IsDeleted = false,
                Staged = StagedStatus.Unset,
                TreeId = file.ObjectId,
                IsSubmodule = file.ObjectType == GitObjectType.Commit
            })
            .ToList();

    public IReadOnlyList<GitItemStatus> GetAllChangedFiles(bool excludeIgnoredFiles = true,
        bool excludeAssumeUnchangedFiles = true, bool excludeSkipWorktreeFiles = true,
        UntrackedFilesMode untrackedFiles = UntrackedFilesMode.Default, CancellationToken cancellationToken = default)
    {
        ExecutionResult exec = GitExecutable.Execute(Commands.GetAllChangedFiles(excludeIgnoredFiles, untrackedFiles), throwOnErrorExit: false, cancellationToken: cancellationToken);
        List<GitItemStatus> result = [.. _getAllChangedFilesOutputParser.Parse(exec.StandardOutput)];
        if (!exec.ExitedSuccessfully)
        {
            // No simple way to pass the error message, create fake file
            result.Add(createErrorGitItemStatus(exec.StandardError));
        }

        if (!excludeAssumeUnchangedFiles || !excludeSkipWorktreeFiles)
        {
            GitArgumentBuilder args = new("ls-files") { "-v" };
            string lsOutput = GitExecutable.GetOutput(args);

            if (!excludeAssumeUnchangedFiles)
            {
                result.AddRange(GetAssumeUnchangedFilesFromString(lsOutput));
            }

            if (!excludeSkipWorktreeFiles)
            {
                result.AddRange(GetSkipWorktreeFilesFromString(lsOutput, excludeAssumeUnchangedFiles));
            }
        }

        return result;

        static IReadOnlyList<GitItemStatus> GetAssumeUnchangedFilesFromString(string lsString)
        {
            List<GitItemStatus> result = [];

            foreach (string line in lsString.LazySplit('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                char statusCharacter = line[0];
                if (char.IsUpper(statusCharacter))
                {
                    // git-ls-files -v will return lowercase status characters for assume unchanged files
                    continue;
                }

                // Get a default status object, then set AssumeUnchanged
                string fileName = line.SubstringAfter(' ');
                GitItemStatus gitItemStatus = GitItemStatus.GetDefaultStatus(fileName);
                gitItemStatus.IsAssumeUnchanged = true;
                result.Add(gitItemStatus);
            }

            return result;
        }

        static IReadOnlyList<GitItemStatus> GetSkipWorktreeFilesFromString(string lsString, bool excludeAssumeUnchangedFiles)
        {
            List<GitItemStatus> result = [];

            foreach (string line in lsString.LazySplit('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                // If both AssumeUnchange and SkipWorktree is set, status will be 's',
                // already handled in GetAssumeUnchangedFilesFromString()
                char statusCharacter = line[0];
                const char SkippedStatus = 'S';
                const char SkippedStatusAssumeUnchanged = 's';
                if (statusCharacter is not SkippedStatus && (!excludeAssumeUnchangedFiles || statusCharacter is not SkippedStatusAssumeUnchanged))
                {
                    continue;
                }

                // Get a default status object, then set SkipWorktree
                string fileName = line.SubstringAfter(' ');
                GitItemStatus gitItemStatus = GitItemStatus.GetDefaultStatus(fileName);
                gitItemStatus.IsSkipWorktree = true;
                result.Add(gitItemStatus);
            }

            return result;
        }
    }

    public IReadOnlyList<GitItemStatus> GetAllChangedFilesWithSubmodulesStatus(CancellationToken cancellationToken = default)
        => GetAllChangedFilesWithSubmodulesStatus(excludeIgnoredFiles: true, excludeAssumeUnchangedFiles: true, excludeSkipWorktreeFiles: true, untrackedFiles: UntrackedFilesMode.Default, cancellationToken);

    public IReadOnlyList<GitItemStatus> GetAllChangedFilesWithSubmodulesStatus(bool excludeIgnoredFiles, bool excludeAssumeUnchangedFiles, bool excludeSkipWorktreeFiles,
        UntrackedFilesMode untrackedFiles, CancellationToken cancellationToken)
    {
        IReadOnlyList<GitItemStatus> status = GetAllChangedFiles(excludeIgnoredFiles, excludeAssumeUnchangedFiles, excludeSkipWorktreeFiles, untrackedFiles, cancellationToken);
        GetSubmoduleCurrentStatus(status);
        return status;
    }

    public void GetSubmoduleCurrentStatus(IReadOnlyList<GitItemStatus> status)
    {
        foreach (GitItemStatus item in status)
        {
            if (item.IsSubmodule)
            {
                GitItemStatus localItem = item;
                localItem.SetSubmoduleStatus(ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    return await SubmoduleHelpers.GetSubmoduleCurrentChangesAsync(this, localItem.Name, localItem.OldName, localItem.Staged == StagedStatus.Index)
                        .ConfigureAwait(false);
                }));
            }
        }
    }

    private void GetSubmoduleDiffStatus(IReadOnlyList<GitItemStatus> status, ObjectId firstId, ObjectId secondId, CancellationToken cancellationToken)
    {
        foreach (GitItemStatus item in status.Where(i => i.IsSubmodule))
        {
            item.SetSubmoduleStatus(
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                    {
                        await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                        return await SubmoduleHelpers.GetSubmoduleDiffChangesAsync(this, item.Name, item.OldName, firstId, secondId, cancellationToken)
                            .ConfigureAwait(false);
                    }));
        }
    }

    public IReadOnlyList<GitItemStatus> GetIndexFiles()
    {
        GitArgumentBuilder args = new("diff")
        {
            "--no-ext-diff",
            "--find-renames",
            "--find-copies",
            "-z",
            "--raw",
            "--cached"
        };
        ExecutionResult exec = GitExecutable.Execute(args, throwOnErrorExit: false);
        if (exec.ExitedSuccessfully)
        {
            return GetDiffChangedFilesFromString(exec.StandardOutput, StagedStatus.Index);
        }

        // This command is a little more expensive because it will return both staged and unstaged files
        ArgumentString command = Commands.GetAllChangedFiles(excludeIgnoredFiles: true, UntrackedFilesMode.No);
        exec = GitExecutable.Execute(command, throwOnErrorExit: false);
        List<GitItemStatus> res = [.. _getAllChangedFilesOutputParser.Parse(exec.StandardOutput).Where(item => (item.Staged == StagedStatus.Index || item.IsStatusOnly))];
        if (!exec.ExitedSuccessfully)
        {
            // No simple way to pass the error message, create fake file
            res.Add(createErrorGitItemStatus(exec.StandardError));
        }

        return res;
    }

    /// <summary>
    /// Parse the output from git-diff --raw.
    /// </summary>
    /// <param name="statusString">output from the git command.</param>
    /// <param name="staged">required to determine if <see cref="StagedStatus"/> allows stage/unstage.</param>
    /// <returns>list with the parsed GitItemStatus.</returns>
    /// <seealso href="https://git-scm.com/docs/git-diff"/>
    private List<GitItemStatus> GetDiffChangedFilesFromString(string statusString, StagedStatus staged)
        => _getAllChangedFilesOutputParser.GetDiffChangedFilesFromString(statusString, staged);

    public IReadOnlyList<GitItemStatus> GetIndexFilesWithSubmodulesStatus()
    {
        IReadOnlyList<GitItemStatus> status = GetIndexFiles();
        GetSubmoduleCurrentStatus(status);
        return status;
    }

    public IReadOnlyList<GitItemStatus> GetWorkTreeFiles()
    {
        return GetAllChangedFiles().Where(x => x.Staged == StagedStatus.WorkTree).ToArray();
    }

    public IReadOnlyList<GitItemStatus> GitStatus(UntrackedFilesMode untrackedFilesMode, IgnoreSubmodulesMode ignoreSubmodulesMode = IgnoreSubmodulesMode.None)
    {
        ArgumentString args = Commands.GetAllChangedFiles(true, untrackedFilesMode, ignoreSubmodulesMode);
        ExecutionResult exec = GitExecutable.Execute(args, throwOnErrorExit: false);
        List<GitItemStatus> result = [.. _getAllChangedFilesOutputParser.Parse(exec.StandardOutput)];
        if (!exec.ExitedSuccessfully)
        {
            // No simple way to pass the error message, create fake file
            result.Add(createErrorGitItemStatus(exec.StandardError));
        }

        return result;
    }

    /// <summary>Indicates whether there are any changes to the repository,
    ///  including any untracked files or directories; excluding submodules.</summary>
    public bool IsDirtyDir()
    {
        return GitStatus(UntrackedFilesMode.All, IgnoreSubmodulesMode.All).Count > 0;
    }

    public async Task<Patch?> GetCurrentChangesAsync(string? fileName, string? oldFileName, bool staged, string extraDiffArguments, Encoding? encoding = null, bool noLocks = false)
    {
        ExecutionResult result = await GitExecutable.ExecuteAsync(Commands.GetCurrentChanges(fileName, oldFileName, staged, extraDiffArguments, noLocks),
            outputEncoding: LosslessEncoding, throwOnErrorExit: false).ConfigureAwait(false);
        if (!result.ExitedSuccessfully)
        {
            // occurs if a submodule in a submodule does not exist
            Trace.WriteLine($"Failure to get current changes: {result.AllOutput}");
            return null;
        }

        IReadOnlyList<Patch> patches = PatchProcessor.CreatePatchesFromString(result.StandardOutput, new Lazy<Encoding>(() => encoding ?? FilesEncoding)).ToList();

        return GetPatch(patches, fileName, oldFileName);
    }

    private async Task<string?> GetFileContentsAsync(string? path)
    {
        GitArgumentBuilder args = new("show") { $"HEAD:{path.ToPosixPath().Quote()}" };
        ExecutionResult result = await GitExecutable.ExecuteAsync(args, throwOnErrorExit: false).ConfigureAwaitRunInline();

        return result.ExitedSuccessfully
            ? result.StandardOutput
            : null;
    }

    /// <summary>
    /// Get the file contents for the HEAD commit
    /// </summary>
    /// <param name="file">The Git status item</param>
    /// <returns>An awaitable task with the requested file contents.</returns>
    public async Task<string?> GetFileContentsAsync(GitItemStatus file)
    {
        if (!file.IsTracked || (file.Staged == StagedStatus.Index && file.IsNew))
        {
            // File is not in Git
            return null;
        }

        StringBuilder contents = new();
        string? currentContents = await GetFileContentsAsync(file.Name).ConfigureAwaitRunInline();
        if (currentContents is not null)
        {
            contents.Append(currentContents);
        }

        if (file.OldName is not null)
        {
            string? oldContents = await GetFileContentsAsync(file.OldName).ConfigureAwaitRunInline();
            if (oldContents is not null)
            {
                contents.Append(oldContents);
            }
        }

        return contents.Length > 0 ? contents.ToString() : null;
    }

    public void UnstageFile(string file)
    {
        GitArgumentBuilder args = new("rm")
        {
            "--cached",
            file.ToPosixPath().QuoteNE()
        };
        GitExecutable.RunCommand(args);
    }

    public void UnstageFileToRemove(string file)
    {
        ArgumentString args = Commands.Reset(ResetMode.ResetIndex, "HEAD", file);
        GitExecutable.RunCommand(args);
    }

    public bool IsDetachedHead()
    {
        return DetachedHeadParser.IsDetachedHead(GetSelectedBranch());
    }

    public string GetCurrentRemote()
    {
        string remote = GetSetting(string.Format(SettingKeyString.BranchRemote, GetSelectedBranch()));
        return remote;
    }

    public string GetRemoteBranch(string branch)
    {
        string remote = GetSetting(string.Format(SettingKeyString.BranchRemote, branch));
        string merge = GetSetting(string.Format(SettingKeyString.BranchMerge, branch));

        if (string.IsNullOrEmpty(remote) || string.IsNullOrEmpty(merge))
        {
            return "";
        }

        return $"{remote}/{merge.RemovePrefix(GitRefName.RefsHeadsPrefix)}";
    }

    public IEnumerable<IGitRef> GetRemoteBranches()
    {
        return GetRefs(RefsFilter.Remotes);
    }

    public IReadOnlyList<IGitRef> GetRemoteServerRefs(string remote, bool tags, bool branches, out string? errorOutput, CancellationToken cancellationToken)
    {
        ExecutionResult executionResult = !tags && !branches
            ? new() // TODO is this an error?
            : GitExecutable.Execute(new GitArgumentBuilder("ls-remote")
                {
                    { tags, "--tags" },
                    { branches, "--heads" },
                    remote.ToPosixPath().QuoteNE()
                },
                throwOnErrorExit: false,
                cancellationToken: cancellationToken);

        // TODO AllOutput is parsed at errors, can this be detected better?
        string output = executionResult.AllOutput;

        if (executionResult.ExitedSuccessfully)
        {
            errorOutput = null;
            return ParseRefs(executionResult.StandardOutput);
        }

        errorOutput = output;
        return [];
    }

    /// <summary>
    /// Get the Git refs.
    /// </summary>
    /// <param name="getRef">Combined refs to search for.</param>
    /// <returns>All Git refs.</returns>
    public IReadOnlyList<IGitRef> GetRefs(RefsFilter getRef)
    {
        // We do not want to lock the repo for background operations.
        // The primary use of 'noLocks' is to run git-status the commit count as a background operation,
        // but to run the same in a foreground for FormCommit.
        //
        // Assume that all GetRefs() are done in the background, which may not be correct in the future.
        const bool noLocks = true;

        ArgumentString cmd = Commands.GetRefs(getRef, noLocks, AppSettings.RefsSortBy, AppSettings.RefsSortOrder);
        ExecutionResult result = GitExecutable.Execute(cmd, throwOnErrorExit: false);
        return result.ExitedSuccessfully
            ? ParseRefs(result.StandardOutput)
            : [];
    }

    public async Task<string[]> GetMergedBranchesAsync(bool includeRemote, bool fullRefname, string? commit, CancellationToken cancellationToken)
    {
        ExecutionResult result = await GitExecutable
            .ExecuteAsync(Commands.MergedBranches(includeRemote, fullRefname, commit), throwOnErrorExit: false, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        ////TODO: Handle non-empty result.StandardError
        return result.StandardOutput.Split(Delimiters.LineFeed, StringSplitOptions.RemoveEmptyEntries);
    }

    public IEnumerable<string> GetMergedBranches(bool includeRemote = false)
    {
        return GitExecutable
            .GetOutput(Commands.MergedBranches(includeRemote))
            .LazySplit('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public IReadOnlyList<string> GetMergedRemoteBranches()
    {
        const string remoteBranchPrefixForMergedBranches = "remotes/";
        const string refsPrefix = "refs/";

        IReadOnlyList<string> remotes = GetRemoteNames();
        ExecutionResult result = GitExecutable.Execute(Commands.MergedBranches(includeRemote: true));
        LazyStringSplit lines = result.StandardOutput.LazySplit('\n');

        return lines
            .Select(b => b.Trim())
            .Where(b => b.StartsWith(remoteBranchPrefixForMergedBranches))
            .Select(b => string.Concat(refsPrefix, b))
            .Where(b => !string.IsNullOrEmpty(GitRefName.GetRemoteName(b, remotes)))
            .ToList();
    }

    public IReadOnlyList<IGitRef> ParseRefs(string refList)
    {
        MatchCollection matches = RefRegex.Matches(refList);

        List<IGitRef> gitRefs = [];
        Dictionary<string, GitRef> headByRemote = [];

        foreach (Match match in matches)
        {
            string refName = match.Groups["refname"].Value;
            ObjectId objectId = ObjectId.Parse(refList, match.Groups["objectid"]);
            string remoteName = GitRefName.GetRemoteName(refName);
            GitRef head = new(this, objectId, refName, remoteName);

            if (GitRefName.IsRemoteHead(refName))
            {
                headByRemote[remoteName] = head;
            }
            else
            {
                gitRefs.Add(head);
            }
        }

        // do not show default head if remote has a branch on the same commit
        foreach (IGitRef gitRef in gitRefs)
        {
            if (headByRemote.TryGetValue(gitRef.Remote, out GitRef? defaultHead) &&
                gitRef.ObjectId == defaultHead.ObjectId)
            {
                headByRemote.Remove(gitRef.Remote);
            }
        }

        gitRefs.AddRange(headByRemote.Values);

        return gitRefs;
    }

    public IReadOnlyList<string> GetAllBranchesWhichContainGivenCommit(ObjectId objectId, bool getLocal, bool getRemote, CancellationToken cancellationToken)
    {
        if (!getLocal && !getRemote)
        {
            return [];
        }

        GitArgumentBuilder args = new("branch")
        {
            { getRemote && getLocal, "-a" },
            { getRemote && !getLocal, "-r" },
            "--contains",
            objectId
        };
        ExecutionResult exec = GitExecutable.Execute(args, throwOnErrorExit: false, cancellationToken: cancellationToken);
        if (!exec.ExitedSuccessfully)
        {
            // Error occurred, no matches (no error presented to the user)
            return [];
        }

        string[] result = exec.StandardOutput.Split(Delimiters.LineFeedAndCarriageReturn, StringSplitOptions.RemoveEmptyEntries);

        // Remove symlink targets as in "origin/HEAD -> origin/master"
        for (int i = 0; i < result.Length; i++)
        {
            string item = result[i];

            // remove prepended branch state "* ", "+ ", "  "
            if (item.Length >= 2 && item[1] == ' ' && item[0] is (' ' or '*' or '+'))
            {
                item = item[2..];
            }

            if (getRemote)
            {
                int idx = item.IndexOf(" ->", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    item = item[..idx];
                }
            }

            result[i] = item;
        }

        return result;
    }

    public IReadOnlyList<string> GetAllTagsWhichContainGivenCommit(ObjectId objectId, CancellationToken cancellationToken)
    {
        ExecutionResult exec = GitExecutable.Execute($"tag --contains {objectId}", throwOnErrorExit: false, cancellationToken: cancellationToken);
        if (!exec.ExitedSuccessfully)
        {
            // Error occurred, no matches (no error presented to the user)
            return [];
        }

        return exec.StandardOutput.Split(Delimiters.GitOutput, StringSplitOptions.RemoveEmptyEntries);
    }

    public string? GetTagMessage(string? tag, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        tag = tag.Trim();

        ExecutionResult exec = GitExecutable.Execute($"cat-file -p {tag}", throwOnErrorExit: false, cancellationToken: cancellationToken);
        if (!exec.ExitedSuccessfully)
        {
            // Error occurred, no message (no error presented to the user)
            return null;
        }

        string output = exec.StandardOutput;
        string[] messageLines = output.Split(Delimiters.NewLines, StringSplitOptions.None);

        return messageLines.Length <= StandardCatFileTagHeaderLength
            ? null
            : messageLines[StandardCatFileTagHeaderLength..]
                .Join(Environment.NewLine)
                .TrimEnd();
    }

    /// <summary>
    /// Returns list of file names which would be ignored.
    /// </summary>
    /// <param name="ignorePatterns">Patterns to ignore (.gitignore syntax).</param>
    public IReadOnlyList<string> GetIgnoredFiles(IEnumerable<string> ignorePatterns)
    {
        List<string> notEmptyPatterns = [.. ignorePatterns.Where(pattern => !string.IsNullOrWhiteSpace(pattern))];

        if (notEmptyPatterns.Count != 0)
        {
            string excludeParams =
                notEmptyPatterns
                .Select(pattern => "-x " + pattern.Quote())
                .Join(" ");

            // filter duplicates out of the result because options -c and -m may return
            // same files at times
            return GitExecutable.GetOutput($"ls-files -z -o -m -c -i {excludeParams}")
                .Split(Delimiters.NullAndLineFeed, StringSplitOptions.RemoveEmptyEntries)
                .Distinct()
                .ToList();
        }
        else
        {
            return [];
        }
    }

    public IReadOnlyList<string> GetFullTree(string id)
    {
        return GitExecutable.GetOutput(
                $"ls-tree -z -r --name-only {id.Quote()}",
                cache: GitCommandCache)
            .Split(Delimiters.NullAndLineFeed);
    }

    public IEnumerable<IObjectGitItem> GetTree(ObjectId commitId, bool full, string fileName = "", CancellationToken cancellationToken = default)
    {
        bool isArtificial = commitId.IsArtificial;
        if (isArtificial && !full)
        {
            throw new ArgumentOutOfRangeException(nameof(full), "Artificial commit requires 'full'.");
        }

        if (commitId == ObjectId.CombinedDiffId)
        {
            throw new ArgumentOutOfRangeException(nameof(commitId), "Cannot use CombinedDiffId.");
        }

        GitArgumentBuilder args = isArtificial
            ? new("ls-files")
            {
                // ls-files with same format as ls-tree
                "-z",
                { commitId == ObjectId.IndexId, "--cached", "--no-cached" },
                { GitVersion.SupportLsFilesFormat, @$"--format=""{_gitTreeParser.GitTreeFormat}""", "--stage" },
                "--",
                fileName.QuoteNE()
            }
            : new("ls-tree")
            {
                // optimized codepath, default is "--format={_gitTreeParser.GitTreeFormat}"
                "-z",
                { full, "-r" },
                { commitId.IsZero ? "HEAD" : commitId.ToString() },
                "--",
                fileName.QuoteNE()
            };

        ExecutionResult result = GitExecutable.Execute(args, cache: isArtificial ? null : GitCommandCache, cancellationToken: cancellationToken);

        if (isArtificial && !GitVersion.SupportLsFilesFormat)
        {
            return _gitTreeParser.ParseLsFiles(result.StandardOutput);
        }

        return _gitTreeParser.Parse(result.StandardOutput);
    }

    public GitBlame Blame(string? fileName, string from, Encoding encoding, string? lines, CancellationToken cancellationToken)
    {
        GitArgumentBuilder args = new("blame")
        {
            "--porcelain",
            { AppSettings.DetectCopyInFileOnBlame, "-M" }, // as git-diff --find-renames
            { AppSettings.DetectCopyInAllOnBlame, "-C" }, // as git-diff --find-copies
            { AppSettings.IgnoreWhitespaceOnBlame, "-w" }, // as git-diff --ignore-all-space
            "-l",
            { lines is not null, $"-L {lines}" },
            from.ToPosixPath().Quote(),
            "--",
            fileName.ToPosixPath().Quote()
        };

        ExecutionResult result = GitExecutable.Execute(
            args,
            cache: GitCommandCache,
            outputEncoding: LosslessEncoding,
            cancellationToken: cancellationToken);

        string output = result.StandardOutput;

        try
        {
            return ParseGitBlame(output, encoding);
        }
        catch
        {
            // Catch all parser errors, and ignore them!
            // We should never get here...
            Debug.WriteLine("Error parsing output from command: {0}\n\nPlease report a bug!", args);

            return new GitBlame([]);
        }
    }

    internal GitBlame ParseGitBlame(string output, Encoding encoding)
    {
        // "git blame --porcelain" produces a stable, machine-readable format which we parse here.
        // Each line in the file is associated with a commit, and one commit may originate many lines
        // in the file, both in contiguous chunks and disparate ranges.
        //
        // The command output walks the file from top to bottom, line by line.
        // Each time a new commit is encountered, its 'header' is presented.
        // Later chunks from the same commit will refer back to this header by
        // the object ID (SHA-1).
        //
        // After this header, the lines from the file are presented, indented.
        //
        // Here is an excerpt from the middle of GE's README.md file:

        // e3268019c66da7534414e9562ececdee5d455b1b 6 6 1
        // author RussKie
        // author-mail <russkie@gmail.com>
        // author-time 1510573702
        // author-tz +1100
        // committer RussKie
        // committer-mail <russkie@gmail.com>
        // committer-time 1510573702
        // committer-tz +1100
        // summary chore: Reformat readme
        // previous cd032fd48a6693b080f38d87388bc0f601db4e02 README.md
        // filename README.md
        //         ## Overview
        // 957ff3ce9193fec3bd2578378e71676841804935 4 7 1
        //
        // e3268019c66da7534414e9562ececdee5d455b1b 8 8 1
        //         Git Extensions is a standalone UI tool for managing git repositories.<br />

        // Where one commit is responsible for multiple contiguous lines, they appear as follows:

        // e3268019c66da7534414e9562ececdee5d455b1b 11 13 9
        //         <table>
        // e3268019c66da7534414e9562ececdee5d455b1b 12 14
        //           <tr>
        // e3268019c66da7534414e9562ececdee5d455b1b 13 15
        //             <th>&nbsp;</th>
        // e3268019c66da7534414e9562ececdee5d455b1b 14 16
        //             <th>Windows</th>
        // e3268019c66da7534414e9562ececdee5d455b1b 15 17
        //             <th>Linux/Mac</th>
        // e3268019c66da7534414e9562ececdee5d455b1b 16 18
        //           </tr>
        // e3268019c66da7534414e9562ececdee5d455b1b 17 19
        //           <tr>
        // e3268019c66da7534414e9562ececdee5d455b1b 18 20
        //             <td>Requirement</td>
        // e3268019c66da7534414e9562ececdee5d455b1b 19 21

        // On the first line here, there are three trailing numbers. The third is the number of
        // lines from the one commit.

        // There are three 'chunks' here. The first includes a commit header.
        // The second and third refer back to a header that would have been presented earlier.
        // We see the content of the chunks, where the first is a markdown header, the second
        // is a blank line, and third is an introductory paragraph about the project.

        Dictionary<ObjectId, GitBlameCommit> commitByObjectId = [];

        // Pre-allocate the list with a capacity estimated from the approximate git blame length to describe a file line
        const int GitBlameLengthPerLineHeuristicValue = 120;
        List<GitBlameLine> lines = new(capacity: Math.Min(Math.Max(256, output.Length / GitBlameLengthPerLineHeuristicValue), 5000));

        bool hasCommitHeader;
        ObjectId objectId;
        int finalLineNumber;
        int originLineNumber;
        string? author;
        string? authorMail;
        DateTime authorTime;
        string? authorTimeZone;
        string? committer;
        string? committerMail;
        DateTime committerTime;
        string? committerTimeZone;
        string? summary;
        string? filename;

        Reset();

        foreach (string line in output.LazySplit('\n').Select(l => l.TrimEnd('\r')))
        {
            Match match = HeaderRegex.Match(line);

            if (match.Success)
            {
                objectId = ObjectId.Parse(line, match.Groups["objectid"]);
                finalLineNumber = int.Parse(match.Groups["finallinenum"].ValueSpan);
                originLineNumber = int.Parse(match.Groups["origlinenum"].ValueSpan);
            }
            else if (line.StartsWith('\t'))
            {
                // The contents of the actual line is output after the above header, prefixed by a TAB. This is to allow adding more header elements later.
                string text = ReEncodeStringFromLossless(line[1..], encoding);

                // objectId is guaranteed to be set by the preceding git blame header line
                ObjectId oid = objectId.IsZero ? throw new InvalidOperationException("Invalid git blame output: missing object ID header before content line.") : objectId;

                GitBlameCommit commit;
                if (hasCommitHeader)
                {
                    // TODO quite a few nullable suppressions here (via ! character) which should be addressed as they hint at a design flaw

                    if (!commitByObjectId.TryGetValue(oid, out GitBlameCommit? commitData))
                    {
                        commit = new GitBlameCommit(
                            oid,
                            author!,
                            authorMail!,
                            authorTime,
                            authorTimeZone!,
                            committer!,
                            committerMail!,
                            committerTime,
                            committerTimeZone!,
                            summary!,
                            filename!);
                        commitByObjectId[oid] = commit;
                    }
                    else
                    {
                        if (filename == commitData.FileName)
                        {
                            commit = commitData;
                        }
                        else
                        {
                            commit = new GitBlameCommit(
                                commitData.ObjectId,
                                commitData.Author,
                                commitData.AuthorMail,
                                commitData.AuthorTime,
                                commitData.AuthorTimeZone,
                                commitData.Committer,
                                commitData.CommitterMail,
                                commitData.CommitterTime,
                                commitData.CommitterTimeZone,
                                commitData.Summary,
                                filename!);
                        }
                    }
                }
                else
                {
                    commit = commitByObjectId[oid];
                }

                lines.Add(new GitBlameLine(commit, finalLineNumber, originLineNumber, text));

                // Start a new header
                Reset();
            }
            else if (line.StartsWith("author "))
            {
                author = ReEncodeStringFromLossless(line["author ".Length..]);
                hasCommitHeader = true;
            }
            else if (line.StartsWith("author-mail "))
            {
                authorMail = ReEncodeStringFromLossless(line["author-mail ".Length..]);
                hasCommitHeader = true;
            }
            else if (line.StartsWith("author-time "))
            {
                authorTime = DateTimeUtils.ParseUnixTime(line.AsSpan("author-time ".Length));
                hasCommitHeader = true;
            }
            else if (line.StartsWith("author-tz "))
            {
                authorTimeZone = line["author-tz ".Length..];
                hasCommitHeader = true;
            }
            else if (line.StartsWith("committer "))
            {
                committer = ReEncodeStringFromLossless(line["committer ".Length..]);
                hasCommitHeader = true;
            }
            else if (line.StartsWith("committer-mail "))
            {
                committerMail = line["committer-mail ".Length..];
                hasCommitHeader = true;
            }
            else if (line.StartsWith("committer-time "))
            {
                committerTime = DateTimeUtils.ParseUnixTime(line.AsSpan("committer-time ".Length..));
                hasCommitHeader = true;
            }
            else if (line.StartsWith("committer-tz "))
            {
                committerTimeZone = line["committer-tz ".Length..];
                hasCommitHeader = true;
            }
            else if (line.StartsWith("summary "))
            {
                summary = ReEncodeStringFromLossless(line["summary ".Length..]);
                hasCommitHeader = true;
            }
            else if (line.StartsWith("filename "))
            {
                filename = ReEncodeFileNameFromLossless(line["filename ".Length..]);
                hasCommitHeader = true;
            }
        }

        return new GitBlame(lines);

        void Reset()
        {
            hasCommitHeader = false;
            objectId = default;
            finalLineNumber = -1;
            originLineNumber = -1;
            author = null;
            authorMail = null;
            authorTime = DateTime.MinValue;
            authorTimeZone = null;
            committer = null;
            committerMail = null;
            committerTime = DateTime.MinValue;
            committerTimeZone = null;
            summary = null;
            filename = null;
        }
    }

    public string? GetFileText(ObjectId id, Encoding encoding, bool stripAnsiEscapeCodes)
    {
        GitArgumentBuilder args = new("cat-file")
        {
            "blob",
            id.ToString().QuoteNE()
        };

        ExecutionResult exec = GitExecutable.Execute(args, outputEncoding: encoding, stripAnsiEscapeCodes: stripAnsiEscapeCodes, throwOnErrorExit: false, cache: GitCommandCache);
        if (!exec.ExitedSuccessfully)
        {
            // blob did not exist, this could be a submodule that is removed
            return null;
        }

        return exec.StandardOutput;
    }

    public ObjectId GetFileBlobHash(string fileName, ObjectId objectId)
    {
        IObjectGitItem[] items = [.. GetTree(objectId, full: true, fileName)];
        return items.Length == 1 && items[0].ObjectType is GitObjectType.Blob
            ? items[0].ObjectId
            : default;
    }

    public Task<MemoryStream?> GetFileStreamAsync(string blob, CancellationToken cancellationToken)
        => GitFileStreamGetter.GetFileStreamAsync(blob, GitCommandRunner, cancellationToken);

    public IEnumerable<string?> GetPreviousCommitMessages(int count, string revision, string authorPattern)
    {
        GitArgumentBuilder args = new("log")
        {
            "-z",
            $"-n {count}",
            revision.Quote(),
            @"--pretty=""format:%B""",
            { !string.IsNullOrEmpty(authorPattern), string.Concat("--author=\"", authorPattern, "\"") }
        };

        ExecutionResult result = GitExecutable.Execute(args, outputEncoding: LosslessEncoding, throwOnErrorExit: false);
        if (!result.ExitedSuccessfully)
        {
            return new[] { string.Empty };
        }

        string[] messages = result.StandardOutput.Split(Delimiters.Null, StringSplitOptions.RemoveEmptyEntries);
        return messages.Length == 0
            ? new[] { string.Empty }
            : messages.Select(ReEncodeCommitMessage);
    }

    public string GetCustomDiffMergeTools(bool isDiff, CancellationToken cancellationToken)
    {
        // Use a global list of custom tools, always use Windows tools (native paths for the app).
        // Note that --gui has no effect here
        GitArgumentBuilder args = new(isDiff ? "difftool" : "mergetool") { "--tool-help" };
        ExecutionResult result = _executor.GitWindowsExecutable.Execute(args, cancellationToken: cancellationToken);
        return result.StandardOutput;
    }

    public void OpenWithDifftoolDirDiff(string? firstRevision, string? secondRevision, string? customTool = null)
    {
        OpenWithDifftool(filename: null, firstRevision: firstRevision, secondRevision: secondRevision, extraDiffArguments: "--dir-diff", customTool: customTool);
    }

    private bool IsWslRepo => !string.IsNullOrEmpty(_executor.WslDistro);

    private IGitCommandRunner GetToolCommandRunner(string? customTool)
    {
        // Use Windows Git if custom tool is selected as the list is native to the application,
        // except for WSL repos where the Windows tool command is adapted and run by WSL Git.
        return string.IsNullOrWhiteSpace(customTool) || IsWslRepo ? GitCommandRunner : _executor.GitWindowsCommandRunner;
    }

    private void AddWslToolCommand(GitArgumentBuilder args, string toolType, string customTool)
    {
        // The Windows config is read on every call as the repo (and thus the need for adaptation) can change.
        string key = $"{toolType[..^4]}tool.{customTool}.cmd";
        GitArgumentBuilder getArgs = new("config") { "--get", key.Quote() };
        ExecutionResult result = _executor.GitWindowsExecutable.Execute(getArgs, throwOnErrorExit: false);
        string command = result.StandardOutput.Trim();
        if (result.ExitedSuccessfully && command.Length > 0)
        {
            args.Add(new GitConfigItem(key, Utils.WslUtil.AdaptDiffMergeToolCommandToWsl(command).Quote()));
        }
    }

    public void OpenWithDifftool(string? filename, string? oldFileName = "", string? firstRevision = GitRevision.IndexGuid, string? secondRevision = GitRevision.WorkTreeGuid, string? extraDiffArguments = null, bool isTracked = true, string? customTool = null)
    {
        GitArgumentBuilder args = new("difftool")
        {
            { string.IsNullOrWhiteSpace(customTool), "--gui", $"--tool={customTool}" },
            "--find-renames",
            "--find-copies",
            "--no-prompt",
            extraDiffArguments,
            _revisionDiffProvider.Get(firstRevision, secondRevision, filename, oldFileName, isTracked)
        };
        if (!string.IsNullOrWhiteSpace(customTool) && IsWslRepo)
        {
            AddWslToolCommand(args, "difftool", customTool);
        }

        GetToolCommandRunner(customTool).RunDetached(args);
    }

    /// <summary>
    /// Compare two Git commitish; blob or rev:path.
    /// Does nothing if either input is null or empty.
    /// </summary>
    /// <param name="firstGitCommit">commitish.</param>
    /// <param name="secondGitCommit">commitish.</param>
    public void OpenFilesWithDifftool(string? firstGitCommit, string? secondGitCommit, string? customTool = null)
    {
        if (string.IsNullOrWhiteSpace(firstGitCommit) || string.IsNullOrWhiteSpace(secondGitCommit))
        {
            return;
        }

        GitArgumentBuilder args = new("difftool")
        {
            { string.IsNullOrWhiteSpace(customTool), "--gui", $"--tool={customTool}" },
            "--find-renames",
            "--find-copies",
            "--no-prompt",
            firstGitCommit.QuoteNE(),
            secondGitCommit.QuoteNE()
        };
        if (!string.IsNullOrWhiteSpace(customTool) && IsWslRepo)
        {
            AddWslToolCommand(args, "difftool", customTool);
        }

        GetToolCommandRunner(customTool).RunDetached(args);
    }

    public ObjectId RevParse(string? revisionExpression)
    {
        if (string.IsNullOrWhiteSpace(revisionExpression) || revisionExpression.Length > 260)
        {
            return default;
        }

        if (ObjectId.TryParse(revisionExpression, out ObjectId objectId))
        {
            return objectId;
        }

        GitArgumentBuilder args = new("rev-parse")
        {
            "--quiet",
            "--verify",
            $"{revisionExpression}~0".Quote()
        };
        ExecutionResult result = GitExecutable.Execute(args, throwOnErrorExit: false);

        return result.ExitedSuccessfully && ObjectId.TryParse(result.StandardOutput, offset: 0, out objectId)
            ? objectId
            : default;
    }

    public ObjectId GetMergeBase(ObjectId a, ObjectId b)
    {
        if (a == b)
        {
            return a;
        }

        GitArgumentBuilder args = new("merge-base")
        {
            a,
            b
        };
        ExecutionResult result = GitExecutable.Execute(args, cache: GitCommandCache, throwOnErrorExit: false);
        string output = result.StandardOutput;

        return ObjectId.TryParse(output, offset: 0, out ObjectId objectId)
            ? objectId
            : default;
    }

    public bool CheckBranchFormat(string branchName)
    {
        ArgumentNullException.ThrowIfNull(branchName);

        if (string.IsNullOrWhiteSpace(branchName))
        {
            return false;
        }

        GitArgumentBuilder args = new("check-ref-format")
        {
            "--branch",
            branchName.QuoteNE()
        };
        return GitExecutable.Execute(args, throwOnErrorExit: false).ExitedSuccessfully;
    }

    public string FormatBranchName(string branchName)
    {
        ArgumentNullException.ThrowIfNull(branchName);

        string fullBranchName = GitRefName.GetFullBranchName(branchName);

        if (RevParse(fullBranchName).IsZero)
        {
            return branchName;
        }

        return fullBranchName;
    }

    public bool IsRunningGitProcess()
    {
        if (_indexLockManager.IsIndexLocked())
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            Process[] processes = Process.GetProcessesByName("git");

            // A process whose command line cannot be read is considered a running git command.
            bool running = processes.Any(p => !IsGitFsMonitorDaemon(p.TryGetCommandLine()));
            foreach (Process p in processes)
            {
                p.Dispose();
            }

            return running;
        }

        // Get processes by "ps" command.
        string cmd = Path.Join(AppSettings.LinuxToolsDir, "ps");
        string[] lines = new Executable(cmd).GetOutput("x").Split(Delimiters.LineFeed);

        if (lines.Length <= 2)
        {
            return false;
        }

        LazyStringSplit headers = lines[0].LazySplit(' ', StringSplitOptions.RemoveEmptyEntries);
        int commandIndex = headers.IndexOf(header => header == "COMMAND");
        for (int i = 1; i < lines.Length; i++)
        {
            string[] columns = lines[i].Split(Delimiters.Space, StringSplitOptions.RemoveEmptyEntries);
            if (commandIndex < columns.Length)
            {
                string command = columns[commandIndex];
                if (command.EndsWith("/git"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    ///  Determines whether the command line is the one git uses to start a <c>git fsmonitor--daemon</c>.
    /// </summary>
    /// <remarks>
    ///  Git starts one daemon per worktree with <c>core.fsmonitor</c> enabled, and it keeps running until it is stopped
    ///  or the worktree is deleted. It does not prevent other git commands from running, so it must not be considered
    ///  as a running git command, otherwise a periodic background fetch would never run.
    /// </remarks>
    internal static bool IsGitFsMonitorDaemon(string? commandLine)
        => commandLine is not null && GitFsMonitorDaemonCommandLineRegex.IsMatch(commandLine);

    /// <summary>
    /// Un-escapes any octal code points embedded within <paramref name="s"/>.
    /// </summary>
    /// <remarks>
    /// If no portions of <paramref name="s"/> contain escaped data, then <paramref name="s"/> is returned.
    /// <para />
    /// If <paramref name="s"/> is <c>null</c> then an empty string is returned.
    /// </remarks>
    /// <example>
    /// <code>UnescapeOctalCodePoints(@"\353\221\220\353\213\244") == "두다"</code>
    /// </example>
    /// <param name="s">The string to unescape.</param>
    /// <returns>The unescaped string, or <paramref name="s"/> if no escaped values were present, or <c>""</c> if <paramref name="s"/> is <c>null</c>.</returns>
    [return: NotNullIfNotNull(nameof(s))]
    public static string? UnescapeOctalCodePoints(string? s)
    {
        if (s is null)
        {
            return null;
        }

        return EscapedOctalCodePointRegex.Replace(
            s,
            match =>
            {
                try
                {
                    return SystemEncoding.GetString(
                        [.. match.Groups["octal"]
                            .Captures.Cast<Capture>()
                            .Select(c => Convert.ToByte(c.Value, 8))]);
                }
                catch (OverflowException)
                {
                    // Octal values greater than 377 overflow a single byte.
                    // These should not be present in the input string.
                    return match.Value;
                }
            });
    }

    [return: NotNullIfNotNull(nameof(fileName))]
    public static string? ReEncodeFileNameFromLossless(string? fileName)
    {
        fileName = ReEncodeStringFromLossless(fileName, SystemEncoding);
        return UnescapeOctalCodePoints(fileName);
    }

    [return: NotNullIfNotNull(nameof(s))]
    public static string? ReEncodeString(string? s, Encoding fromEncoding, Encoding toEncoding)
    {
        if (s is null || fromEncoding.WebName == toEncoding.WebName)
        {
            return s;
        }

        byte[] bytes = fromEncoding.GetBytes(s);
        return toEncoding.GetString(bytes);
    }

    /// <summary>
    /// Re-encodes string from Commands.LosslessEncoding to toEncoding.
    /// </summary>
    [return: NotNullIfNotNull(nameof(s))]
    public static string? ReEncodeStringFromLossless(string? s, Encoding? toEncoding)
    {
        if (toEncoding is null)
        {
            return s;
        }

        return ReEncodeString(s, LosslessEncoding, toEncoding);
    }

    [return: NotNullIfNotNull(nameof(s))]
    public string? ReEncodeStringFromLossless(string? s)
    {
        return ReEncodeStringFromLossless(s, LogOutputEncoding);
    }

    [return: NotNullIfNotNull(nameof(s))]
    public string? ReEncodeCommitMessage(string? s)
    {
        return ReEncodeStringFromLossless(s, LogOutputEncoding)?.Trim();
    }

    /// <summary>
    /// header part of show result is encoded in logoutputencoding (including re-encoded commit message).
    /// diff part is raw data in file's original encoding.
    /// s should be encoded in LosslessEncoding.
    /// </summary>
    [return: NotNullIfNotNull(nameof(s))]
    public string? ReEncodeShowString(string? s)
    {
        if (string.IsNullOrEmpty(s))
        {
            return s;
        }

        int p = s.IndexOf("diff --git");
        string header;
        string diffHeader;
        string diffContent;
        string diff;
        if (p > 0)
        {
            header = s[..p];
            diff = s[p..];
        }
        else
        {
            header = string.Empty;
            diff = s;
        }

        p = diff.IndexOf("@@");
        if (p > 0)
        {
            diffHeader = diff[..p];
            diffContent = diff[p..];
        }
        else
        {
            diffHeader = string.Empty;
            diffContent = diff;
        }

        header = ReEncodeString(header, LosslessEncoding, LogOutputEncoding);
        diffHeader = ReEncodeFileNameFromLossless(diffHeader);
        diffContent = ReEncodeString(diffContent, LosslessEncoding, FilesEncoding);
        return header + diffHeader + diffContent;
    }

    public override string ToString()
    {
        return WorkingDir;
    }

    public string? GetLocalTrackingBranchName(string remoteName, string branch)
    {
        string branchName = remoteName.Length > 0 ? branch[(remoteName.Length + 1)..] : branch;
        IGitConfigSettingsGetter localGitConfigSettings = LocalGitConfigSettings;
        foreach ((string setting, string value) in localGitConfigSettings.GetAllValues())
        {
            (string section, string? subsection, string name) = IGitConfigSettingsGetter.SplitSetting(setting);
            if (section == "branch" && name == "remote" && value == remoteName)
            {
                string? remoteBranch = localGitConfigSettings.GetValue(string.Format(SettingKeyString.BranchMerge, subsection))?.Replace("refs/heads/", string.Empty);
                if (remoteBranch == branchName)
                {
                    return subsection;
                }
            }
        }

        return branchName;
    }

    public IReadOnlyList<GitItemStatus> GetCombinedDiffFileList(ObjectId mergeCommitObjectId)
    {
        GitArgumentBuilder args = new("diff-tree")
        {
            "--name-only",
            "-z",
            "--cc",
            "--no-commit-id",
            mergeCommitObjectId
        };

        string fileList = GitExecutable.GetOutput(args);

        if (string.IsNullOrWhiteSpace(fileList))
        {
            return [];
        }

        LazyStringSplit files = fileList.LazySplit('\0', StringSplitOptions.RemoveEmptyEntries);

        return files.Select(
            file => new GitItemStatus(name: file)
            {
                IsChanged = true,
                IsTracked = true,
                IsDeleted = false,
                IsNew = false,
                Staged = StagedStatus.None
            }).ToList();
    }

    public bool GetCombinedDiffContent(
        ObjectId objectIdOfMergeCommit,
        string filePath,
        string extraArgs,
        Encoding encoding,
        out string diffOfConflict,
        bool useGitColoring,
        IGitCommandConfiguration commandConfiguration,
        CancellationToken cancellationToken)
    {
        GitArgumentBuilder args = new("diff-tree", commandConfiguration)
        {
            { AppSettings.OmitUninterestingDiff, "--cc", "-c -p" },
            "--no-commit-id",
            { AppSettings.UseHistogramDiffAlgorithm, "--histogram" },
            { useGitColoring, "--color=always" },
            extraArgs,
            objectIdOfMergeCommit,
            "--",
            filePath.ToPosixPath().Quote()
        };

        ExecutionResult result = GitExecutable.Execute(
            args,
            cache: GitCommandCache,
            outputEncoding: LosslessEncoding,
            stripAnsiEscapeCodes: !useGitColoring,
            throwOnErrorExit: false,
            cancellationToken: cancellationToken);

        if (!result.ExitedSuccessfully)
        {
            diffOfConflict = result.AllOutput;
            return false;
        }

        if (string.IsNullOrEmpty(result.StandardOutput))
        {
            diffOfConflict = "";
            return true;
        }

        List<Patch> patches = [.. PatchProcessor.CreatePatchesFromString(result.StandardOutput, new Lazy<Encoding>(() => encoding))];

        Patch? patch = GetPatch(patches, filePath, filePath);
        if (patch is null)
        {
            diffOfConflict = "";
            return false;
        }

        diffOfConflict = patch.Text ?? "";
        return true;
    }

    public bool StopTrackingFile(string filename)
    {
        GitArgumentBuilder args = new("rm")
        {
            "--cached",
            filename.ToPosixPath().Quote()
        };
        return GitExecutable.Execute(args, throwOnErrorExit: false).ExitedSuccessfully;
    }

    /// <summary>
    /// Finds the most recent tag that is reachable from a commit
    /// </summary>
    /// <param name="commitId">The commit where to start searching</param>
    /// <returns>Tag name if it exists, otherwise null</returns>
    public string? GetDescribe(ObjectId commitId, CancellationToken cancellationToken)
    {
        GitArgumentBuilder args = new("describe")
        {
            "--tags",
            "--first-parent",
            "--abbrev=40",
            commitId
        };

        ExecutionResult exec = GitExecutable.Execute(args, throwOnErrorExit: false, cancellationToken: cancellationToken);
        return exec.ExitedSuccessfully
            ? exec.StandardOutput.TrimEnd()
            : null;
    }

    private static GitItemStatus createErrorGitItemStatus(string gitOutput)
    {
        return new GitItemStatus(name: GitError) { IsStatusOnly = true, ErrorMessage = gitOutput.Replace('\0', '\t') };
    }

    public (int TotalCount, Dictionary<string, int> CountByName) GetCommitsByContributor(DateTime? since = null, DateTime? until = null)
    {
        Dictionary<string, int> countByName = [];
        int totalCommits = 0;

        GitArgumentBuilder args = new("shortlog")
        {
            "--all",
            "-s",
            "-n",
            "--no-merges",
            GetDateParameter("--since", since),
            GetDateParameter("--until", until)
        };

        ExecutionResult result = GitExecutable.Execute(args);
        LazyStringSplit lines = result.StandardOutput.LazySplit('\n');

        foreach (string line in lines)
        {
            Match match = ShortlogRegex.Match(line);

            if (!match.Success)
            {
                continue;
            }

            int count = int.Parse(match.Groups["count"].ValueSpan);
            string name = match.Groups["name"].Value;

            totalCommits += count;

            if (!countByName.TryGetValue(name, out int oldCount))
            {
                countByName[name] = count;
            }
            else
            {
                // Sometimes this happen because of wrong encoding
                countByName[name] = oldCount + count;
            }
        }

        return (totalCommits, countByName);

        static string GetDateParameter(string param, DateTime? date)
        {
            return date is not null
                ? $"{param}=\"{date:yyyy-MM-dd hh:mm:ss}\""
                : "";
        }
    }

    public void SetGitSetting(GitSettingLevel settingLevel, string setting, string? value, bool append = false)
    {
        Commands.SetGitSetting(GitExecutable, settingLevel, setting, value, append);

        EffectiveGitConfigSettings.Invalidate();
        if (settingLevel == GitSettingLevel.Local)
        {
            LocalGitConfigSettings.Invalidate();
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor
    {
        private readonly GitModule _gitModule;

        public TestAccessor(GitModule gitModule)
        {
            _gitModule = gitModule;
        }

        public GitExecutor.TestAccessor Executor => ((GitExecutor)_gitModule._executor).GetTestAccessor();

        public DistributedSettings? EffectiveSettings => _gitModule._effectiveSettings;

        public FrozenDictionary<string, Color>? RemoteColors => _gitModule._remoteColors;

        public GitArgumentBuilder UpdateIndexCmd(bool showErrorsWhenStagingFiles) => GitModule.UpdateIndexCmd(showErrorsWhenStagingFiles);

        public List<GitItemStatus> GetDiffChangedFilesFromString(string statusString, StagedStatus staged)
            => _gitModule.GetDiffChangedFilesFromString(statusString, staged);

        public List<GitWorktree> ParseWorktrees(string output, char separator)
            => _gitModule.ParseWorktrees(output, separator);

        public StagedStatus GetStagedStatus(ObjectId firstId, ObjectId secondId, ObjectId parentToSecond)
            => GitModule.GetStagedStatus(firstId, secondId, parentToSecond);

        public static string GetConflictPartFileName(string fileName, string side, int processId)
            => GitModule.GetConflictPartFileName(fileName, side, processId);

        public static string GetAvailableFileName(string basePath, Func<string, bool> fileExists)
            => GitModule.GetAvailableFileName(basePath, fileExists);

        public static string GetGitKPath(string gitCommand) => GitModule.GetGitKPath(gitCommand);
    }
}
