using Avalonia.Controls;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public static class MergeConflictHandler
{
    public static bool HandleMergeConflicts(IGitUICommands commands, IWin32Window? owner, bool offerCommit = true, bool offerUpdateSubmodules = true)
    {
        // A native process can finish as its owner closes. The conflict stays available on the next open.
        if (owner is Window { PlatformImpl: null })
        {
            return false;
        }

        if (commands.Module.InTheMiddleOfConflictedMerge())
        {
            if (MessageBoxes.ConfirmResolveMergeConflicts(owner))
            {
                SolveMergeConflicts(commands, owner, offerCommit);
            }

            return true;
        }

        if (offerUpdateSubmodules)
        {
            commands.UpdateSubmodules(owner);
        }

        return false;
    }

    // Retain the draft after a failed Git command unless the command actually started conflict recovery.
    internal static bool HasPendingOperation(IGitModule module, string operationHead)
        => module.InTheMiddleOfConflictedMerge(throwOnErrorExit: false)
            || module.GitExecutable.Execute(
                $"-c core.warnAmbiguousRefs=false rev-parse --symbolic-full-name --verify {operationHead}",
                throwOnErrorExit: false).StandardOutput.Trim() == operationHead;

    private static void SolveMergeConflicts(IGitUICommands commands, IWin32Window? owner, bool offerCommit)
    {
        if (commands.Module.InTheMiddleOfConflictedMerge())
        {
            commands.StartResolveConflictsDialog(owner, offerCommit);
        }

        if (commands.Module.InTheMiddleOfPatch())
        {
            if (MessageBoxes.MiddleOfPatchApply(owner))
            {
                commands.StartApplyPatchDialog(owner);
            }
        }
        else if (commands.Module.InTheMiddleOfRebase())
        {
            if (MessageBoxes.MiddleOfRebase(owner))
            {
                commands.StartTheContinueRebaseDialog(owner);
            }
        }
    }
}
