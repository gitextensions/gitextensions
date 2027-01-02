using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;

namespace GitCommands.Git;

public static partial class Commands
{
    /// <summary>
    ///  Get all config settings from git according to the scope.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <param name="settingLevel">The scope for the config.</param>
    /// <returns>The names and values of the settings delimited by '\0'.</returns>
    public static string GetGitSettings(this IExecutable gitExecutable, GitSettingLevel settingLevel)
    {
        GitArgumentBuilder args = new("config")
            {
                gitExecutable.SupportNewGitConfigSyntax() ? "list" : "--list",
                settingLevel switch
                {
                    GitSettingLevel.Effective => "",
                    GitSettingLevel.Local => "--local",
                    GitSettingLevel.Global => "--global",
                    GitSettingLevel.SystemWide => "--system",
                    _ => throw new ArgumentOutOfRangeException(nameof(settingLevel))
                },
                "--includes",
                "--null"
            };
        ExecutionResult result = gitExecutable.Execute(args, throwOnErrorExit: false);

        if (result.ExitedSuccessfully)
        {
            return result.StandardOutput;
        }

        if (result.StandardError.StartsWith("fatal: unable to read config file") && result.StandardError.TrimEnd().EndsWith(": No such file or directory"))
        {
            return "";
        }

        result.ThrowIfErrorExit("Error getting config values");
        return "unreachable code";
    }

    /// <summary>
    ///  Gets the name of the currently checked out branch.
    /// </summary>
    /// <param name="gitExecutor">The IGitExecutor for the repo of interest.</param>
    /// <param name="emptyIfDetached">Defines the value returned if HEAD is detached. <see langword="true"/> to return <see cref="string.Empty"/>; <see langword="false"/> to return "(no branch)".</param>
    /// <returns>
    ///  The name of the branch (for example: "main"); the value requested by <paramref name="emptyIfDetached"/>, if HEAD is detached; <see cref="DetachedHeadParser.UnknownBranchName"/> if it fails to retrieve the branch name for any reason (for example, if the repository is not reachable).
    /// </returns>
    public static string GetSelectedBranch(IGitExecutor gitExecutor, bool emptyIfDetached = false)
    {
        if (!gitExecutor.IsReftableRepo && !string.IsNullOrEmpty(gitExecutor.WorkingDir))
        {
            string head = GetSelectedBranchFast(gitExecutor.GetGitDirectory(), emptyIfDetached);

            if (head == ".invalid")
            {
                gitExecutor.IsReftableRepo = true;
            }
            else if (head.Length > 0)
            {
                gitExecutor.IsReftableRepo = false;
                return head;
            }
        }

        // A repository of the history may have been deleted, or be on a share that is offline.
        // Git would only fail to start there, and that is tried again on each update of the branch names.
        if (!string.IsNullOrEmpty(gitExecutor.WorkingDir) && !Directory.Exists(gitExecutor.WorkingDir))
        {
            return DetachedHeadParser.UnknownBranchName;
        }

        GitArgumentBuilder args = new("symbolic-ref")
        {
            "--quiet",
            "HEAD"
        };

        try
        {
            ExecutionResult result = gitExecutor.GitExecutable.Execute(args, throwOnErrorExit: false);

            if (result.ExitedSuccessfully)
            {
                return result.StandardOutput[GitRefName.RefsHeadsPrefix.Length..].TrimEnd();
            }

            return emptyIfDetached ? string.Empty : DetachedHeadParser.DetachedBranch;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to read repo '{gitExecutor.WorkingDir}': {ex.Message}");
        }

        return DetachedHeadParser.UnknownBranchName;

        // Attempt to read the branch name from the HEAD file instead of calling a git command.
        // Dirty but fast. This sometimes fails. In reftable repos, it always returns ".invalid".
        static string GetSelectedBranchFast(string gitDirectory, bool emptyIfDetached)
        {
            string headFileContents;
            try
            {
                // eg. "/path/to/repo/.git/HEAD"
                string headFileName = Path.Join(gitDirectory, "HEAD");

                if (!File.Exists(headFileName))
                {
                    return string.Empty;
                }

                headFileContents = File.ReadAllText(headFileName, GitExecutor.SystemEncoding);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                // ignore inaccessible file
                return string.Empty;
            }

            // eg. "ref: refs/heads/master"
            //     "9601551c564b48208bccd50b705264e9bd68140d"

            if (!headFileContents.StartsWith("ref: "))
            {
                return emptyIfDetached ? string.Empty : DetachedHeadParser.DetachedBranch;
            }

            const string prefix = "ref: refs/heads/";

            if (!headFileContents.StartsWith(prefix))
            {
                return string.Empty;
            }

            return headFileContents[prefix.Length..].TrimEnd();
        }
    }

    /// <summary>
    ///  Gets the commit ID of the currently checked out commit.
    ///  If the repo is bare, has no commits or is corrupt, a zero <see cref="ObjectId"/> is returned.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <returns>The commit ID of HEAD; a zero <see cref="ObjectId"/> if it could not be determined.</returns>
    public static ObjectId GetCurrentCheckout(this IExecutable gitExecutable)
    {
        GitArgumentBuilder args = new("rev-parse") { "HEAD" };
        ExecutionResult result = gitExecutable.Execute(args, throwOnErrorExit: false);

        return result.ExitedSuccessfully && ObjectId.TryParse(result.StandardOutput, offset: 0, out ObjectId objectId)
            ? objectId
            : default;
    }

    /// <summary>
    ///  Gets the first tag pointing at HEAD.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <returns>The name of the first tag; <see langword="null"/> if there is no tag at HEAD or git fails.</returns>
    public static string? GetFirstTagPointingAtHead(this IExecutable gitExecutable)
    {
        GitArgumentBuilder args = new("tag")
        {
            // One tag per line, even if column.ui or column.tag is set to "always"
            "--no-column",
            "--points-at",
            "HEAD"
        };
        ExecutionResult result = gitExecutable.Execute(args, throwOnErrorExit: false);

        if (!result.ExitedSuccessfully)
        {
            return null;
        }

        string tags = result.StandardOutput;
        (int beginning, int length) = tags.LazySplitRanges('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return length == 0 ? null : tags.Substring(beginning, length);
    }

    /// <summary>
    ///  Gets the first branch pointing at HEAD, local branches before remote-tracking branches.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <returns>The short name of the first branch; <see langword="null"/> if there is no branch at HEAD or git fails.</returns>
    public static string? GetFirstBranchPointingAtHead(this IExecutable gitExecutable)
    {
        GitArgumentBuilder args = new("for-each-ref")
        {
            "--points-at HEAD",
            "--format=%(refname)",
            GitRefName.RefsHeadsPrefix,
            GitRefName.RefsRemotesPrefix
        };
        ExecutionResult result = gitExecutable.Execute(args, throwOnErrorExit: false);

        if (!result.ExitedSuccessfully)
        {
            return null;
        }

        // refs/heads sorts before refs/remotes; skip the symbolic remote HEAD (refs/remotes/origin/HEAD)
        string refs = result.StandardOutput;
        foreach ((int beginning, int length) in refs.LazySplitRanges('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string refName = refs.Substring(beginning, length);
            if (refName.StartsWith(GitRefName.RefsHeadsPrefix, StringComparison.Ordinal))
            {
                return refName.Substring(GitRefName.RefsHeadsPrefix.Length);
            }

            if (refName.StartsWith(GitRefName.RefsRemotesPrefix, StringComparison.Ordinal) && !refName.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                return refName.Substring(GitRefName.RefsRemotesPrefix.Length);
            }
        }

        return null;
    }

    /// <summary>
    ///  Removes a git config (sub)section.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <param name="settingLevel">The scope for the config (must not be <see cref="GitSettingLevel.Effective"/>).</param>
    /// <param name="section">The name of the section.</param>
    /// <param name="subsection">The optional name of the subsection.</param>
    public static void RemoveConfigSection(this IExecutable gitExecutable, GitSettingLevel settingLevel, string section, string? subsection = null)
    {
        GitArgumentBuilder args = new("config")
            {
                gitExecutable.SupportNewGitConfigSyntax() ? "remove-section" : "--remove-section",
                settingLevel switch
                {
                    GitSettingLevel.Local => "--local",
                    GitSettingLevel.Global => "--global",
                    GitSettingLevel.SystemWide => "--system",
                    GitSettingLevel.Effective or _ => throw new ArgumentOutOfRangeException(nameof(settingLevel))
                },
                "--",
                subsection is null ? section : @$"""{section}.{subsection}"""
            };
        gitExecutable.Execute(args);
    }

    /// <summary>
    ///  Sets or unsets a git config setting.
    /// </summary>
    /// <param name="gitExecutable">The <see cref="IGitExecutor.GitExecutable"/> for the affected repo.</param>
    /// <param name="settingLevel">The scope for the config (must not be <see cref="GitSettingLevel.Effective"/>).</param>
    /// <param name="setting">The name of the setting (may contain dots, e.g. "core.autocrlf").</param>
    /// <param name="value">The value of the setting or <see langword="null"/> for removing the setting.</param>
    public static void SetGitSetting(this IExecutable gitExecutable, GitSettingLevel settingLevel, string setting, string? value, bool append)
    {
        bool isSet = !string.IsNullOrEmpty(value);
        bool newSyntax = gitExecutable.SupportNewGitConfigSyntax();
        GitArgumentBuilder args = new("config")
            {
                { newSyntax, isSet ? "set" : "unset" },
                { !newSyntax && !isSet, "--unset" },
                { isSet && append, newSyntax ? "--append" : "--add" },
                settingLevel switch
                {
                    GitSettingLevel.Local => "--local",
                    GitSettingLevel.Global => "--global",
                    GitSettingLevel.SystemWide => "--system",
                    GitSettingLevel.Effective or _ => throw new ArgumentOutOfRangeException(nameof(settingLevel))
                },
                "--",
                setting.Quote(),
                { isSet, QuoteSettingValue(value) }
            };
        ExecutionResult result = gitExecutable.Execute(args, throwOnErrorExit: false);
        const int exitCodeOnUnsetNotExistingSetting = 5;
        if (isSet || result.ExitCode != exitCodeOnUnsetNotExistingSetting)
        {
            result.ThrowIfErrorExit();
        }

        return;

        string QuoteSettingValue(string? value)
        {
            value = value.Quote();

            // Quote diff / merge placeholders so that they are not evaluated by the WSL shell
            return PathUtil.IsWslPath(gitExecutable.WorkingDir)
                ? value.Replace("$", @"\$")
                : value;
        }
    }

    /// <summary>
    ///  Removes a linked worktree, falling back to deleting its directory if git refuses.
    /// </summary>
    /// <param name="module">The repository the worktree belongs to.</param>
    /// <param name="worktreePath">The path of the worktree as seen by Git Extensions.</param>
    /// <param name="errorMessage">The reason why the worktree could not be removed.</param>
    /// <returns><see langword="true"/> if the worktree has been removed; otherwise <see langword="false"/>.</returns>
    public static bool TryRemoveWorktree(this IGitModule module, string worktreePath, [NotNullWhen(returnValue: false)] out string? errorMessage)
    {
        ExecutionResult result = module.RemoveWorktreeByGit(worktreePath);
        if (result.ExitedSuccessfully)
        {
            errorMessage = null;
            return true;
        }

        // git refuses e.g. a locked worktree, which Git Extensions has always deleted regardless.
        if (!TryDeleteWorktreeDirectory(worktreePath, result, out errorMessage))
        {
            return false;
        }

        ExecutionResult pruneResult = module.GitExecutable.Execute(new GitArgumentBuilder("worktree") { "prune" }, throwOnErrorExit: false);
        if (!pruneResult.ExitedSuccessfully)
        {
            errorMessage = pruneResult.StandardError.Trim();
            return false;
        }

        return true;
    }

    /// <summary>
    ///  Removes a worktree with its directory, but not if git refuses, e.g. because the worktree is locked.
    ///  Unlike <see cref="TryRemoveWorktree"/>, it does not prune, which would make git forget all other missing worktrees, too.
    /// </summary>
    public static bool TryRemoveWorktreeUnlessRefused(this IGitModule module, string worktreePath, [NotNullWhen(returnValue: false)] out string? errorMessage)
    {
        // git dies with this code before it deletes anything, e.g. if the worktree is locked or not known to git (any more).
        const int refusedExitCode = 128;

        ExecutionResult result = module.RemoveWorktreeByGit(worktreePath);
        if (result.ExitedSuccessfully)
        {
            errorMessage = null;
            return true;
        }

        // If git fails to delete the directory, e.g. because of a long path, it removes the administrative files nevertheless.
        // So what is left can be deleted, unless the worktree is still listed.
        if (result.ExitCode == refusedExitCode
            || module.GetWorktrees().Any(worktree => string.Equals(worktree.Path, worktreePath, StringComparison.OrdinalIgnoreCase)))
        {
            errorMessage = result.StandardError.Trim();
            return false;
        }

        return TryDeleteWorktreeDirectory(worktreePath, result, out errorMessage);
    }

    private static bool TryDeleteWorktreeDirectory(string worktreePath, ExecutionResult gitResult, [NotNullWhen(returnValue: false)] out string? errorMessage)
    {
        if (worktreePath.TryDeleteDirectory(out string? deleteErrorMessage))
        {
            errorMessage = null;
            return true;
        }

        errorMessage = $"{gitResult.StandardError.Trim()}\n{deleteErrorMessage}".Trim();
        return false;
    }

    private static ExecutionResult RemoveWorktreeByGit(this IGitModule module, string worktreePath)
    {
        // Let git delete the directory: WSL git runs inside the distro and can delete symlinks in a
        // \\wsl$ worktree (e.g. those of a Python venv), which Windows cannot open. Windows git (used if
        // WSL git is disabled or the WSL file system is mapped to a drive) fails on them like
        // Directory.Delete does, so the fallback of the callers then reports the same error as before.
        // git also removes the administrative files, so no prune is needed.
        // --force also removes a worktree with local changes or submodules.
        GitArgumentBuilder args = new("worktree")
        {
            "remove",
            "--force",
            module.GetPathForGitExecution(worktreePath).Quote()
        };
        return module.GitExecutable.Execute(args, throwOnErrorExit: false);
    }

    private static bool SupportNewGitConfigSyntax(this IExecutable gitExecutable) => GitVersion.CurrentVersion(gitExecutable).SupportNewGitConfigSyntax;
}
