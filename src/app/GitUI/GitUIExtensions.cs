using System.Text;
using System.Text.RegularExpressions;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitUI.Editor;
using GitUI.Editor.Diff;
using GitUI.UserControls;
using GitUI.UserControls.RevisionGrid;
using Microsoft;
using ResourceManager;

namespace GitUI;

public static partial class GitUIExtensions
{
    [GeneratedRegex(@"\n\s*(@@|##)\s+(?<file>[^#:\n]+)", RegexOptions.ExplicitCapture)]
    private static partial Regex FileNameRegex { get; }

    /// <summary>
    ///  The views in which <see cref="ViewChangesAsync"/> shows the changes of an item.
    /// </summary>
    private enum ChangesView
    {
        GitItem,
        RangeDiff,
        Grep,
        CombinedDiff,
        Submodule,
        Difftastic,
        Patch,
    }

    /// <summary>
    /// View the changes between the revisions, if possible as a diff.
    /// </summary>
    /// <param name="fileViewer">Current FileViewer.</param>
    /// <param name="item">The FileStatusItem to present changes for.</param>
    /// <param name="line">The line to display.</param>
    /// <param name="defaultText">default text if no diff is possible.</param>
    /// <param name="openWithDiffTool">The difftool command to open with.</param>
    /// <param name="additionalCommandInfo">If the diff is range-diff, this contains the current path filter.</param>
    /// <returns>Task to view.</returns>
    public static async Task ViewChangesAsync(this FileViewer fileViewer,
        FileStatusItem? item,
        CancellationToken cancellationToken,
        int? line = null,
        string defaultText = "",
        Action? openWithDiffTool = null,
        string additionalCommandInfo = null!,
        bool forceFileView = false)
    {
        if (item?.Item.IsStatusOnly ?? false)
        {
            // Present error (e.g. parsing Git)
            await fileViewer.ViewTextAsync(item.Item.Name, item.Item.ErrorMessage ?? "", cancellationToken: cancellationToken);
            return;
        }

        if (item?.Item is null || item.SecondRevision?.ObjectId is null)
        {
            if (!string.IsNullOrWhiteSpace(defaultText))
            {
                await fileViewer.ViewTextAsync(item?.Item?.Name, defaultText, cancellationToken: cancellationToken);
                return;
            }

            await fileViewer.ClearAsync();
            return;
        }

        ObjectId firstId = item.FirstRevision?.ObjectId ?? item.SecondRevision.FirstParentId;

        openWithDiffTool ??= OpenWithDiffTool;

        ChangesView view = GetChangesView(fileViewer, item, firstId, forceFileView);
        if (view is ChangesView.GitItem)
        {
            // View blob guid from revision, or file for worktree
            await fileViewer.ViewGitItemAsync(item, line, openWithDiffTool, cancellationToken: cancellationToken);
            return;
        }

        if (view is ChangesView.RangeDiff)
        {
            // Git range-diff has cubic runtime complexity and can be slow and memory consuming,
            // give an indication of what is going on
            string range = item.BaseA.IsZero || item.BaseB.IsZero
                ? $"{firstId}...{item.SecondRevision.ObjectId}"
                : $"{item.BaseA}..{firstId} {item.BaseB}..{item.SecondRevision.ObjectId}";
            await fileViewer.ViewTextAsync(fileName: null, $"git range-diff {range} -- {additionalCommandInfo}", cancellationToken: cancellationToken);

            ExecutionResult result = await fileViewer.Module.GetRangeDiffAsync(
                    firstId,
                    item.SecondRevision.ObjectId,
                    item.BaseA,
                    item.BaseB,
                    fileViewer.GetExtraDiffArguments(isRangeDiff: true),
                    additionalCommandInfo,
                    useGitColoring: true,
                    commandConfiguration: RangeDiffHighlightService.GetGitCommandConfiguration(fileViewer.Module),
                    cancellationToken);

            if (!result.ExitedSuccessfully)
            {
                string output = $"{result.StandardError}{Environment.NewLine}Git output (exit code: {result.ExitCodeDisplay}): {Environment.NewLine}{result.StandardOutput}";
                await fileViewer.ViewTextAsync(item?.Item?.Name, text: output, cancellationToken: cancellationToken);
                return;
            }

            // Try set highlighting from first found filename
            Match match = FileNameRegex.Match(result.StandardOutput);
            string filename = match.Groups["file"].Success ? match.Groups["file"].Value : item.Item.Name;

            await fileViewer.ViewRangeDiffAsync(filename, result.StandardOutput, cancellationToken: cancellationToken);
            return;
        }

        if (view is ChangesView.Grep)
        {
            Validates.NotNull(item.Item.GrepString);
            IGitCommandConfiguration commandConfiguration = GrepHighlightService.GetGitCommandConfiguration(fileViewer.Module);
            ExecutionResult result = await fileViewer.Module.GetGrepFileAsync(
                    item.SecondRevision.ObjectId,
                    item.Item.Name,
                    fileViewer.GetExtraGrepArguments(),
                    item.Item.GrepString,
                    useGitColoring: true,
                    showFunctionName: true,
                    commandConfiguration: commandConfiguration,
                    fileViewer.Encoding,
                    cancellationToken);

            if (!result.ExitedSuccessfully)
            {
                string output = $"{result.StandardError}{Environment.NewLine}Git command (exit code: {result.ExitCodeDisplay}): {result}{Environment.NewLine}";
                await fileViewer.ViewTextAsync(item?.Item?.Name, text: output, cancellationToken: cancellationToken);
                return;
            }

            await fileViewer.ViewGrepAsync(item, text: result.StandardOutput, cancellationToken: cancellationToken);
            return;
        }

        if (view is ChangesView.CombinedDiff)
        {
            bool result = fileViewer.Module.GetCombinedDiffContent(item.SecondRevision.ObjectId, item.Item.Name,
                fileViewer.GetExtraDiffArguments(isCombinedDiff: true),
                fileViewer.Encoding,
                out string diffOfConflict,
                useGitColoring: fileViewer.PatchUseGitColoring,
                commandConfiguration: CombinedDiffHighlightService.GetGitCommandConfiguration(fileViewer.Module, AppSettings.UseGitColoring),
                cancellationToken);

            if (!result)
            {
                string output = $"Git command exit code: {result}{Environment.NewLine}{diffOfConflict}";
                await fileViewer.ViewTextAsync(item?.Item?.Name, text: diffOfConflict, cancellationToken: cancellationToken);
                return;
            }

            if (string.IsNullOrWhiteSpace(diffOfConflict))
            {
                await fileViewer.ViewTextAsync(item?.Item?.Name, text: TranslatedStrings.UninterestingDiffOmitted, cancellationToken: cancellationToken);
                return;
            }

            await fileViewer.ViewCombinedDiffAsync(item, text: diffOfConflict, line: line, openWithDifftool: openWithDiffTool, cancellationToken: cancellationToken);
            return;
        }

        if (view is ChangesView.Submodule)
        {
            // Use the pre-computed status when available (e.g. FileStatusList),
            // otherwise compute it fresh. A null result (the submodule is not
            // available in this scenario) must fall back to the fresh computation
            // so that the sha can be displayed instead of an error.
            GitSubmoduleStatus? status = await item.Item.GetSubmoduleStatusAsync();
            if (status is null)
            {
                status = await SubmoduleHelpers.GetSubmoduleDiffChangesAsync(fileViewer.Module, item.Item.Name, item.Item.OldName, firstId, item.SecondRevision.ObjectId, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            string subText = status is null
                ? $"Failed to get status for submodule \"{item.Item.Name}\""
                : await Task.Run(() => SubmoduleResources.GetSubmoduleStatusText(fileViewer.Module, status), cancellationToken)
                    .ConfigureAwait(continueOnCapturedContext: false);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            await fileViewer.ViewPatchAsync(item, text: subText, line: line, openWithDifftool: openWithDiffTool, cancellationToken: cancellationToken);
            return;
        }

        if (view is ChangesView.Difftastic)
        {
            bool isTracked = item.Item.IsTracked || (!item.Item.TreeId.IsZero && !item.SecondRevision.ObjectId.IsZero);
            (ArgumentString diffArgs, string extraCacheKey) = fileViewer.GetDifftasticArguments();

            // set file name as null to not change the restore lineno
            await fileViewer.ViewTextAsync(fileName: null, $"git difftool {diffArgs} -- {item.Item.Name}", cancellationToken: cancellationToken);

            ExecutionResult result = await fileViewer.Module.GetSingleDifftoolAsync(firstId, item.SecondRevision.ObjectId, item.Item.Name, item.Item.OldName,
                diffArgs,
                cacheResult: true,
                extraCacheKey,
                isTracked,
                useGitColoring: true,
                cancellationToken);

            if (!result.ExitedSuccessfully)
            {
                string output = $"Git command exit code: {result.ExitCodeDisplay}{Environment.NewLine}{result.StandardError}";
                await fileViewer.ViewTextAsync(item?.Item?.Name, text: output, cancellationToken: cancellationToken);
                return;
            }

            await fileViewer.ViewDifftasticAsync(item.Item.Name, text: result.StandardOutput, cancellationToken: cancellationToken);
            return;
        }

        // diff of text file
        string selectedPatch = (await GetSelectedPatchAsync(fileViewer, firstId, item.SecondRevision.ObjectId, item.Item, cancellationToken))
            ?? defaultText;

        await fileViewer.ViewPatchAsync(item, text: selectedPatch, line: line, openWithDifftool: openWithDiffTool, cancellationToken: cancellationToken);
        return;

        void OpenWithDiffTool()
        {
            fileViewer.Module.OpenWithDifftool(
                item.Item.Name,
                item.Item.OldName,
                firstId.IsZero ? null : firstId.ToString(),
                item.SecondRevision.ObjectId.ToString(),
                isTracked: item.Item.IsTracked);
        }
    }

    /// <summary>
    ///  Gets the text that <see cref="ViewChangesAsync"/> shows for <paramref name="item"/>, without showing it.
    /// </summary>
    /// <param name="fileViewer">The FileViewer that would show the text.</param>
    /// <param name="item">The FileStatusItem to get the text for.</param>
    /// <param name="forceFileView">Whether the file would be shown instead of its changes.</param>
    /// <param name="cancellationToken">The token to cancel the Git command.</param>
    /// <returns>The text, or <see langword="null"/> if it is known only once shown, e.g. for a range-diff or a submodule.</returns>
    public static async Task<string?> GetChangesTextAsync(this FileViewer fileViewer,
        FileStatusItem item,
        bool forceFileView,
        CancellationToken cancellationToken)
    {
        // Getting the diff of a skip-worktree file changes the index, which must not happen for several files at once.
        if (item.Item is null || item.Item.IsStatusOnly || item.Item.IsSkipWorktree || item.SecondRevision?.ObjectId is not ObjectId secondId)
        {
            return null;
        }

        ObjectId firstId = item.FirstRevision?.ObjectId ?? item.SecondRevision.FirstParentId;
        ChangesView view = GetChangesView(fileViewer, item, firstId, forceFileView);
        if (view is ChangesView.GitItem)
        {
            return await fileViewer.GetGitItemTextAsync(item.Item, secondId, cancellationToken);
        }

        if (view is not ChangesView.Patch)
        {
            return null;
        }

        string text = await GetSelectedPatchAsync(fileViewer, firstId, secondId, item.Item, cancellationToken) ?? "";
        if (!fileViewer.PatchUseGitColoring)
        {
            return text;
        }

        // The escape sequences are removed before the text is shown, see PatchHighlightService.
        StringBuilder sb = new(text.Length);
        AnsiEscapeUtilities.ParseEscape(text, sb, textMarkers: []);
        return sb.ToString();
    }

    private static ChangesView GetChangesView(FileViewer fileViewer, FileStatusItem item, ObjectId firstId, bool forceFileView)
        => item.Item switch
        {
            _ when forceFileView => ChangesView.GitItem,
            { IsSubmodule: false } file when file.IsNew || firstId.IsZero || (!file.IsDeleted && FileHelper.IsImage(file.Name)) => ChangesView.GitItem,
            { IsRangeDiff: true } => ChangesView.RangeDiff,
            { GrepString: string grepString } when !string.IsNullOrWhiteSpace(grepString) => ChangesView.Grep,
            _ when firstId == ObjectId.CombinedDiffId => ChangesView.CombinedDiff,
            { IsSubmodule: true } => ChangesView.Submodule,
            _ when AppSettings.DiffDisplayAppearance.Value == GitCommands.Settings.DiffDisplayAppearance.Difftastic && fileViewer.IsDifftasticEnabled.Value => ChangesView.Difftastic,
            _ => ChangesView.Patch,
        };

    private static async Task<string?> GetSelectedPatchAsync(
        FileViewer fileViewer,
        ObjectId firstId,
        ObjectId selectedId,
        GitItemStatus file,
        CancellationToken cancellationToken)
    {
        Patch? patch;
        string? errorMessage;

        IGitModule module = fileViewer.Module;
        bool isSkipWorktree = file.IsSkipWorktree;
        if (isSkipWorktree)
        {
            module.SkipWorktreeFiles([file], skipWorktree: false, out _);
        }

        try
        {
            (patch, errorMessage) = await GetItemPatchAsync(module, file, firstId, selectedId,
                fileViewer.GetExtraDiffArguments(), fileViewer.PatchUseGitColoring, fileViewer.Encoding, cancellationToken);
        }
        finally
        {
            if (isSkipWorktree)
            {
                try
                {
                    file.IsSkipWorktree = false;
                    module.SkipWorktreeFiles([file], skipWorktree: true, out _);
                }
                finally
                {
                    file.IsSkipWorktree = true;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        return patch?.Text ?? errorMessage;

        static async Task<(Patch? patch, string? errorMessage)> GetItemPatchAsync(
            IGitModule module,
            GitItemStatus file,
            ObjectId firstId,
            ObjectId secondId,
            string diffArgs,
            bool useGitColoring,
            Encoding encoding,
            CancellationToken cancellationToken)
        {
            // Files with tree guid should be presented with normal diff
            bool isTracked = file.IsTracked || (!file.TreeId.IsZero && !secondId.IsZero);

            return await module.GetSingleDiffAsync(firstId, secondId, file.Name, file.OldName, diffArgs, encoding, true, isTracked,
                useGitColoring,
                PatchHighlightService.GetGitCommandConfiguration(module, useGitColoring),
                cancellationToken);
        }
    }

    public static void RemoveIfExists(this TabControl tabControl, TabPage page)
    {
        if (tabControl.TabPages.Contains(page))
        {
            tabControl.TabPages.Remove(page);
        }
    }

    public static void InsertIfNotExists(this TabControl tabControl, int index, TabPage page)
    {
        if (!tabControl.TabPages.Contains(page))
        {
            tabControl.TabPages.Insert(index, page);
        }
    }

    public static void Mask(this Control control)
    {
        if (FindMaskPanel(control) is null)
        {
            LoadingControl panel = new()
            {
                Dock = DockStyle.Fill,
                IsAnimating = true,
                BackColor = SystemColors.AppWorkspace
            };
            control.Controls.Add(panel);
            panel.BringToFront();
        }
    }

    public static void UnMask(this Control control)
    {
        LoadingControl? panel = FindMaskPanel(control);
        if (panel is not null)
        {
            control.Controls.Remove(panel);
            panel.Dispose();
        }
    }

    private static LoadingControl? FindMaskPanel(Control control)
    {
        return control.Controls.Cast<Control>().OfType<LoadingControl>().FirstOrDefault();
    }

    public static IEnumerable<TreeNode> AllNodes(this TreeView tree)
    {
        return tree.Nodes.AllNodes();
    }

    private static IEnumerable<TreeNode> AllNodes(this TreeNodeCollection nodes)
    {
        foreach (TreeNode node in nodes)
        {
            yield return node;

            foreach (TreeNode subNode in node.Nodes.AllNodes())
            {
                yield return subNode;
            }
        }
    }

    public static Control FindFocusedControl(this ContainerControl container)
    {
        while (true)
        {
            if (container.ActiveControl is ContainerControl activeContainer)
            {
                container = activeContainer;
            }
            else
            {
                return container.ActiveControl!;
            }
        }
    }
}
