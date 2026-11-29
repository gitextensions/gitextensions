using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUIPluginInterfaces;

namespace GitUI.Compat;

internal static class StashSelection
{
    internal const string ListArguments = "stash list --format=%gd%x00%H%x00%gs";

    internal static List<(GitStash Stash, ObjectId Id)> Read(IGitModule module)
    {
        // Keep each reflog selector, displayed subject and object ID from the same Git snapshot.
        List<(GitStash Stash, ObjectId Id)> stashes = [];
        foreach (string line in module.GitExecutable.GetOutput(ListArguments).Split('\n'))
        {
            string[] fields = line.TrimEnd('\r').Split('\0', 3);
            if (fields.Length == 3 && ObjectId.TryParse(fields[1], out ObjectId id)
                && GitStash.TryParse($"{fields[0]}: {fields[2]}", out GitStash? stash))
            {
                stashes.Add((stash, id));
            }
        }

        return stashes;
    }

    internal static ObjectId SaveForAutomaticRestore(IGitUICommands commands, IWin32Window? owner, bool includeUntrackedFiles)
    {
        IGitModule module = commands.Module;
        List<(GitStash Stash, ObjectId Id)> before = Read(module);
        if (!commands.StashSave(owner, includeUntrackedFiles))
        {
            return default;
        }

        List<(GitStash Stash, ObjectId Id)> after = Read(module);
        if (after.Count != before.Count + 1
            || !before.Select(item => item.Id).SequenceEqual(after.Skip(1).Select(item => item.Id)))
        {
            return default;
        }

        ObjectId saved = after[0].Id;
        return before.Any(item => item.Id == saved) ? default : saved;
    }

    internal static void PopAutomaticallySaved(IGitUICommands commands, IWin32Window? owner, ObjectId savedId)
    {
        IGitModule module = commands.Module;
        GitStash[] matches = [.. Read(module).Where(item => item.Id == savedId).Select(item => item.Stash).Take(2)];
        if (matches is [GitStash stash] && IsCurrent(module, stash.Name, savedId))
        {
            commands.StashPop(owner, stash.Name);
        }
    }

    internal static bool IsCurrent(IGitModule module, string selector, ObjectId id)
        => !id.IsZero && module.RevParse(selector) == id;
}
