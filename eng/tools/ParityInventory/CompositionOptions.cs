namespace GitExtensions.ParityInventory;

// parity-scaffolding: Reads the optional view and platform evidence for composition.
internal sealed record CompositionOptions(
    string Repository,
    string Ledger,
    string Inventory,
    string Families,
    string? PlatformReceipt,
    string? ViewReceipt,
    string? NativeReview,
    string Report,
    bool Apply)
{
    internal static CompositionOptions Parse(string[] args)
    {
        Dictionary<string, string> paths = new(StringComparer.Ordinal);
        bool apply = false;
        for (int i = 1; i < args.Length; i++)
        {
            string key = args[i];
            if (key == "--apply")
            {
                apply = true;
            }
            else if ((key is "--repository" or "--ledger" or "--inventory" or "--families" or "--platform-receipt"
                      or "--view-receipt" or "--native-review" or "--report")
                     && i + 1 < args.Length)
            {
                paths.Add(key, args[++i]);
            }
            else
            {
                throw new ArgumentException($"Unknown or incomplete composition option {key}.");
            }
        }

        string repository = Path.GetFullPath(Required("--repository"));
        string ledger = Required("--ledger");
        string report = Required("--report");
        if (CompositionEvidence.Resolve(repository, ledger).Equals(CompositionEvidence.Resolve(repository, report),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ArgumentException("The composition report needs a different path from the ledger.");
        }

        return new CompositionOptions(repository, ledger, Required("--inventory"), Required("--families"),
            paths.GetValueOrDefault("--platform-receipt"), paths.GetValueOrDefault("--view-receipt"),
            paths.GetValueOrDefault("--native-review"), report, apply);

        string Required(string key) => paths.TryGetValue(key, out string? value)
            ? value
            : throw new ArgumentException($"Missing composition option {key}.");
    }
}
