using System.Runtime.CompilerServices;
using System.Text;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using Microsoft;

namespace GitUI.Compat;

internal static class GitIndexPaths
{
    private static readonly ConditionalWeakTable<IGitModule, SemaphoreSlim> SkipWorktreeLocks = new();

    internal static bool StageFiles(IGitModule module, IReadOnlyList<GitItemStatus> files, out string allOutput)
    {
        bool wereErrors = false;
        StringBuilder output = new();
        string[] nonDeletedFiles = [.. files.Where(file => !file.IsDeleted).Select(file => file.Name.TrimEnd('/'))];
        string[] deletedFiles = [.. files.Where(file => file.IsDeleted).Select(file => file.Name)];

        if (nonDeletedFiles.Length != 0)
        {
            GitArgumentBuilder update = new("update-index",
                gitOptions: AppSettings.ShowErrorsWhenStagingFiles ? default : (ArgumentString)"-c core.safecrlf=false")
            {
                "--add", "-z", "--stdin"
            };
            ExecutionResult execution = UpdateIndex(module, update, nonDeletedFiles);
            wereErrors |= !execution.ExitedSuccessfully;
            output.AppendLine(execution.AllOutput);
        }

        if (deletedFiles.Length != 0)
        {
            GitArgumentBuilder update = new("update-index") { "--remove", "-z", "--stdin" };
            ExecutionResult execution = UpdateIndex(module, update, deletedFiles);
            wereErrors |= !execution.ExitedSuccessfully;
            output.Append(execution.AllOutput);
        }

        allOutput = output.ToString();
        return !wereErrors;
    }

    internal static void BatchUnstageFiles(IGitModule module, IEnumerable<GitItemStatus> files, Action<BatchProgressEventArgs>? progressCallback = null)
    {
        List<string> filesToRemove = [];
        List<string> newFiles = [];
        List<string> deletedFiles = [];
        foreach (GitItemStatus file in files)
        {
            if (file.IsNew)
            {
                (file.IsDeleted ? deletedFiles : newFiles).Add(file.Name);
                continue;
            }

            filesToRemove.Add(file.Name);
            if (file.IsRenamed)
            {
                string? oldName = file.OldName;
                Validates.NotNull(oldName);
                filesToRemove.Add(oldName);
            }
        }

        // The displayed filenames are literal Git operands, including names containing pathspec syntax.
        if (filesToRemove.Count > 0)
        {
            ArgumentString reset = Commands.Reset(ResetMode.ResetIndex, "HEAD", quiet: progressCallback is null);
            ResetPaths(module, $"--literal-pathspecs {reset}", filesToRemove, progressCallback);
        }

        if (newFiles.Count > 0)
        {
            GitArgumentBuilder reset = new("reset", gitOptions: "--literal-pathspecs") { "--" };
            ResetPaths(module, reset, newFiles);
        }

        if (deletedFiles.Count > 0)
        {
            GitArgumentBuilder update = new("update-index") { "--force-remove", "-z", "--stdin" };
            _ = UpdateIndex(module, update, deletedFiles);
        }
    }

    internal static IReadOnlyList<GitItemStatus> ReadIndexFlags(
        IGitModule module,
        bool excludeAssumeUnchangedFiles,
        bool excludeSkipWorktreeFiles,
        CancellationToken cancellationToken)
    {
        GitArgumentBuilder arguments = new("ls-files") { "-v", "-z" };

        // Git's text listing quotes non-ASCII and special path characters.
        ExecutionResult execution = module.GitExecutable.Execute(
            arguments, outputEncoding: GitModule.SystemEncoding, stripAnsiEscapeCodes: false, cancellationToken: cancellationToken);
        List<GitItemStatus> assumeUnchanged = [];
        List<GitItemStatus> skipWorktree = [];
        foreach (string entry in execution.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            char statusCharacter = entry[0];
            if (!excludeAssumeUnchangedFiles && !char.IsUpper(statusCharacter))
            {
                GitItemStatus status = GitItemStatus.GetDefaultStatus(entry[2..]);
                status.IsAssumeUnchanged = true;
                assumeUnchanged.Add(status);
            }
            else if (!excludeSkipWorktreeFiles && statusCharacter is 'S' or 's')
            {
                GitItemStatus status = GitItemStatus.GetDefaultStatus(entry[2..]);
                status.IsSkipWorktree = true;
                skipWorktree.Add(status);
            }
        }

        return [.. assumeUnchanged, .. skipWorktree];
    }

    internal static void AssumeUnchangedFiles(IGitModule module, IEnumerable<GitItemStatus> files, bool assumeUnchanged)
        => SetIndexFlag(
            module, files.Where(file => file.IsAssumeUnchanged != assumeUnchanged),
            assumeUnchanged ? "--assume-unchanged" : "--no-assume-unchanged", throwOnErrorExit: false);

    internal static async Task SkipWorktreeFilesAsync(IGitModule module, IReadOnlyList<GitItemStatus> files, bool skipWorktree)
    {
        SemaphoreSlim gate = SkipWorktreeLocks.GetValue(module, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            SetIndexFlag(
                module, files.Where(file => file.IsSkipWorktree != skipWorktree),
                skipWorktree ? "--skip-worktree" : "--no-skip-worktree", throwOnErrorExit: true);
        }
        finally
        {
            gate.Release();
        }
    }

    internal static async Task<string?> ReadSkippedWorktreeFileAsync(
        IGitModule module, GitItemStatus file, Func<Task<string?>> read, CancellationToken cancellationToken)
    {
        SemaphoreSlim gate = SkipWorktreeLocks.GetValue(module, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            GitArgumentBuilder arguments = new("ls-files", gitOptions: "--literal-pathspecs") { "-v", "-z", "--", file.Name.ToPosixPath().Quote() };
            string status = module.GitExecutable.Execute(arguments, cancellationToken: cancellationToken).StandardOutput;
            if (status.Length == 0 || status[0] is not ('S' or 's'))
            {
                return await read();
            }

            // Finish restoring the preview's temporary flag before a queued explicit menu action changes it.
            SetIndexFlag(module, [file], "--no-skip-worktree", throwOnErrorExit: true);
            try
            {
                return await read();
            }
            finally
            {
                SetIndexFlag(module, [file], "--skip-worktree", throwOnErrorExit: true);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    internal static bool StopTrackingFile(IGitModule module, string fileName)
    {
        GitArgumentBuilder remove = new("rm", gitOptions: "--literal-pathspecs")
        {
            "--cached",
            "--",
            fileName.ToPosixPath().Quote()
        };
        return module.GitExecutable.Execute(remove, throwOnErrorExit: false).ExitedSuccessfully;
    }

    private static void SetIndexFlag(IGitModule module, IEnumerable<GitItemStatus> files, string flag, bool throwOnErrorExit)
    {
        string[] paths = [.. files.Select(file => file.Name)];
        if (paths.Length > 0)
        {
            GitArgumentBuilder update = new("update-index") { flag, "-z", "--stdin" };
            _ = UpdateIndex(module, update, paths, throwOnErrorExit);
        }
    }

    private static ExecutionResult UpdateIndex(
        IGitModule module, ArgumentString command, IReadOnlyList<string> files, bool throwOnErrorExit = false)
    {
        // Git's NUL input preserves quotes, line breaks and literal Unix backslashes in status names.
        return module.GitExecutable.Execute(command, inputWriter =>
        {
            foreach (string file in files)
            {
                byte[] input = EncodingHelper.ConvertTo(GitModule.SystemEncoding, file.ToPosixPath() + '\0');
                inputWriter.BaseStream.Write(input);
            }
        }, GitModule.SystemEncoding, throwOnErrorExit: throwOnErrorExit);
    }

    private static void ResetPaths(
        IGitModule module,
        ArgumentString command,
        IReadOnlyList<string> files,
        Action<BatchProgressEventArgs>? progressCallback = null)
    {
        ArgumentBuilder builder = new() { command };
        _ = module.GitExecutable.RunBatchCommand(builder.BuildBatchArguments(files.Select(file => file.ToPosixPath().QuoteNE())), progressCallback);
    }
}
