using GitCommands;
using GitExtensions.Extensibility.Git;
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

    internal static bool IsCurrent(IGitModule module, string selector, ObjectId id)
        => !id.IsZero && module.RevParse(selector) == id;
}
