namespace GitExtensions.ParityInventory;

// parity-scaffolding: Hosts the temporary functional parity inventory tool.
internal static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["placement", "--output", string output])
            {
                IReadOnlyList<PlatformPlacement> rows = PlatformPlacement.Inspect();
                File.WriteAllText(output, InventoryJson.Serialize(rows));
                Console.WriteLine($"Reported {rows.Count} platform sites. Placement does not affect findings or credit.");
                return 0;
            }

            if (args.FirstOrDefault()?.Equals("ledger", StringComparison.OrdinalIgnoreCase) == true)
            {
                ParityLedger ledger = LedgerRunner.Run(LedgerOptions.Parse(args));
                Console.WriteLine(
                    $"Wrote {ledger.Components.Count} ledger entries; "
                    + $"{ledger.Components.Count(component => component.Complete)} are complete.");
                return 0;
            }

            if (args.FirstOrDefault()?.Equals("sweep", StringComparison.OrdinalIgnoreCase) == true)
            {
                InventorySweepResult sweep = InventorySweepRunner.Run(SweepOptions.Parse(args));
                Console.WriteLine(
                    $"Assessed {sweep.Summary.MappingCount} mappings and {sweep.Summary.AnalyzedTypeCount} types; "
                    + $"wrote {sweep.Summary.FindingCount} actionable findings plus "
                    + $"{sweep.Summary.DependentFindingCount} dependent findings and recorded "
                    + $"{sweep.Summary.AdaptedCommentCount} adapted comments plus "
                    + $"{sweep.Summary.AcceptedFrameworkDeviationCount} accepted framework deviations at "
                    + $"{Path.GetFullPath(sweep.OutputFile)}.");
                return 0;
            }

            if (args.FirstOrDefault()?.Equals("compose", StringComparison.OrdinalIgnoreCase) == true)
            {
                CompositionOptions composition = CompositionOptions.Parse(args);
                CompositionResult result = CompositionRunner.Run(composition.Repository, composition.Ledger, composition.Inventory,
                    composition.Families, composition.PlatformReceipt, composition.Report, composition.Apply,
                    composition.ViewReceipt, composition.NativeReview);
                int credits = result.Components.Sum(component => component.Credits.Count);
                Console.WriteLine($"Checked {result.Components.Count} ledger rows against the supplied evidence. "
                    + $"{credits} credits {(composition.Apply ? "written" : "available")}.");
                return 0;
            }

            InventoryOptions options = InventoryOptions.Parse(args);
            InventoryReport report = InventoryRunner.Run(options);
            Console.WriteLine(
                $"Compared {report.Original.Parts.Count} original and {report.Twin.Parts.Count} twin parts; "
                + $"wrote {report.Summary.FindingCount} actionable findings plus "
                + $"{report.Summary.DependentFindingCount} dependent findings and recorded "
                + $"{report.Summary.AdaptedCommentCount} adapted comments plus "
                + $"{report.Summary.AcceptedFrameworkDeviationCount} accepted framework deviations at "
                + $"{Path.GetFullPath(options.OutputFile)}.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
