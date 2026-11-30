using System.Text;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;

namespace GitUI.Compat;

internal static class GitResetChanges
{
    internal static void ResetChanges(IGitModule module, ObjectId resetId, IReadOnlyList<GitItemStatus> selectedItems, bool resetAndDelete, IFullPathResolver fullPathResolver, out StringBuilder output, Action<BatchProgressEventArgs>? progressAction = null)
    {
        if (resetId.IsArtificial && resetId != ObjectId.IndexId)
        {
            throw new InvalidOperationException(nameof(resetId));
        }

        // unstage first (to reset conflicts)
        if (resetId != ObjectId.IndexId)
        {
            Lazy<List<GitItemStatus>> initialStatus = new(() => [.. module.GetAllChangedFilesWithSubmodulesStatus(cancellationToken: default)]);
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

            GitIndexPaths.BatchUnstageFiles(module, filesToUnstage, progressAction);
        }

        List<string> filesInUse = [];
        List<string> filesToCheckout = [];
        List<string> filesToReset = [];
        List<string> filesCannotCheckout = [];
        HashSet<GitItemStatus> deletedItems = [];
        output = new();
        Lazy<List<GitItemStatus>> postUnstageStatus = new(() => [.. module.GetAllChangedFilesWithSubmodulesStatus(cancellationToken: default)]);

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

        output.Append(CheckoutIndexFiles(module, filesToReset));
        output.Append(CheckoutFiles(module, filesToCheckout, resetId, force: false));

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

        static bool DeletableItem(GitItemStatus item) => item.IsNew || item.IsRenamed;

        // For normal commits: 'git-checkout <objectId> --' must be used for Unmerged but will not work on e.g. SkipWorktree.
        static bool UnmergedNotIndex(GitItemStatus item, Lazy<List<GitItemStatus>> status)
            => item.IsUnmerged && !status.Value.Any(i => !i.IsDeleted && !i.IsNew && i.Name == item.Name);

        // 'git-checkout --' must be used for Index (git-reset will copy HEAD to Index, git-restore from 2.25 could be used).
        // However, Unmerged (Conflict) files cannot be checked out to Index.
        static bool UnmergedIndex(GitItemStatus item, Lazy<List<GitItemStatus>> status)
            => status.Value.Any(i => (i.IsUnmerged || (i.IsNew && i.Staged == item.Staged)) && i.Name == item.Name) || !status.Value.Any(i => i.Name == item.Name);
    }

    private static string CheckoutIndexFiles(IGitModule module, IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            return string.Empty;
        }

        return module.GitExecutable.GetBatchOutput(new GitArgumentBuilder("checkout-index")
            {
                "--index",
                "--force",
                "--"
            }
            .BuildBatchArguments(files.Select(file => file.ToPosixPath().QuoteNE())));
    }

    private static string CheckoutFiles(IGitModule module, IReadOnlyList<string> files, ObjectId objectId, bool force)
    {
        if (files.Count == 0 || (objectId.IsArtificial && objectId != ObjectId.IndexId))
        {
            return string.Empty;
        }

        // Reset to index has no objectId string
        string revStr;
        if (objectId == ObjectId.IndexId)
        {
            revStr = string.Empty;
        }
        else if (objectId.IsZero)
        {
            ObjectId headObjectId = module.RevParse("HEAD");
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
        return module.GitExecutable.RunBatchCommand(new GitArgumentBuilder("checkout", gitOptions: "--literal-pathspecs")
            {
                { force, "--force" },
                revStr,
                "--"
            }
            .BuildBatchArguments(files.Select(file => file.ToPosixPath().QuoteNE())))
            ?.StandardOutput ?? string.Empty;
    }
}
