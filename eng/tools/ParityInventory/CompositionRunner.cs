using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Records the composition decisions and applies them only to the eligible axes.
internal static class CompositionRunner
{
    private const string CreditPrefix = "Verified by composition from ";
    private const string StalePrefix = "The recorded composition proof no longer applies. ";

    private static readonly string[] _platforms = ["windows", "linux-x11", "linux-wayland", "flatpak"];
    private static readonly string[] _compositionAxes = ["behavioralState", "themingAndColor", "platform"];
    private static readonly string[] _axisNames =
        ["structural", "functional", "visual", "themingAndColor", "behavioralState", "platform"];
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal static CompositionResult Run(
        string repository,
        string ledgerPath,
        string inventoryPath,
        string familyManifest,
        string? platformReceipt,
        string reportPath,
        bool apply,
        string? viewReceipt = null,
        string? nativeReview = null)
    {
        string resolvedLedger = CompositionEvidence.Resolve(repository, ledgerPath);
        string originalLedger = File.ReadAllText(resolvedLedger);
        JsonObject ledger = JsonNode.Parse(originalLedger)?.AsObject()
            ?? throw new InvalidDataException($"Could not read the ledger at {ledgerPath}.");
        JsonArray components = ledger["components"]!.AsArray();
        JsonObject inventory = CompositionEvidence.Load(repository, inventoryPath);
        CompositionProofs proofs = CompositionEvidence.Read(repository, familyManifest, platformReceipt);
        CompositionViewEvidence? views = viewReceipt is null ? null : new(repository, viewReceipt);
        NativePairReview? native = nativeReview is null ? null : new(repository, nativeReview);
        string inventoryDirectory = Path.GetDirectoryName(inventoryPath) ?? ".";
        string commit = CompositionEvidence.ReadString(inventory, "analyzedCommit");
        Dictionary<string, JsonObject> mappings = inventory["mappings"]!.AsArray().Cast<JsonObject>()
            .ToDictionary(row => CompositionEvidence.ReadString(row, "source"), StringComparer.Ordinal);
        HashSet<string> mappedViews = mappings.Values
            .Where(row => CompositionEvidence.ReadString(row, "twin").EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            .SelectMany(row => CompositionEvidence.ReadStrings(row, "typeNames"))
            .Select(name => name[(name.LastIndexOf('.') + 1)..])
            .ToHashSet(StringComparer.Ordinal);
        Dictionary<string, (string[] Original, string[] Twin)> parts = inventory["types"]!.AsArray().Cast<JsonObject>()
            .ToDictionary(row => CompositionEvidence.ReadString(row, "typeName"), ReadParts, StringComparer.Ordinal);
        List<CompositionRow> decisions = [];

        foreach (JsonObject component in components.Cast<JsonObject>())
        {
            string source = CompositionEvidence.ReadString(component, "source");
            string twin = CompositionEvidence.ReadString(component, "twin");
            JsonObject mapping = mappings[source];
            if (CompositionEvidence.ReadString(mapping, "twin") != twin)
            {
                throw new InvalidDataException($"The inventory and ledger use different twins for {source}.");
            }

            Dictionary<string, string> files = new(StringComparer.Ordinal);
            List<string> unresolved = [];
            string[] mappedParts =
            [
                .. CompositionEvidence.ReadStrings(mapping, "typeNames")
                    .SelectMany(type => parts.TryGetValue(type, out var pair) ? pair.Twin : Array.Empty<string>())
                    .Append(twin),
            ];
            IEnumerable<string> companionParts = mappedParts
                .Select(path => path.EndsWith(".axaml.cs", StringComparison.OrdinalIgnoreCase) ? path[..^3]
                    : path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase) ? path + ".cs" : null)
                .OfType<string>()
                .Where(path => File.Exists(CompositionEvidence.Resolve(repository, path)));
            IEnumerable<string> paths = mappedParts.Concat(companionParts).Distinct(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                string resolved = CompositionEvidence.Resolve(repository, path);
                if (File.Exists(resolved))
                {
                    files.Add(path, File.ReadAllText(resolved));
                }
                else
                {
                    unresolved.Add($"{path} could not be inspected.");
                }
            }

            if (CompositionEvidence.ReadString(mapping, "analysisStatus") == "unsupported")
            {
                unresolved.Add("The inventory could not resolve the complete set of twin parts.");
            }

            Dictionary<string, string> originals = new(StringComparer.Ordinal);
            foreach (string path in CompositionEvidence.ReadStrings(mapping, "typeNames")
                         .SelectMany(type => parts.TryGetValue(type, out var pair) ? pair.Original : Array.Empty<string>())
                         .Append(source).Distinct(StringComparer.Ordinal))
            {
                string resolved = CompositionEvidence.Resolve(repository, path);
                if (File.Exists(resolved))
                {
                    originals.Add(path, File.ReadAllText(resolved));
                }
            }

            ThemeInspection inspection = ThemeInspection.Inspect(files, originals, unresolved);
            CompositionDecision decision = CompositionEligibility.Check(files, proofs.Controls, proofs.VerifiedFamilies, mappedViews);
            decision = decision with
            {
                ViewIssues = [.. decision.ViewIssues, .. unresolved],
                PlatformIssues = [.. decision.PlatformIssues, .. unresolved],
            };
            List<string> common = [.. unresolved];
            bool needsNative = false;
            foreach (string view in inspection.Views)
            {
                if (NativePairReview.Required(files[view], inspection.CustomDrawing))
                {
                    needsNative = true;
                    common.AddRange(native?.Check(view) ?? [$"Missing native review of {view}."]);
                }
            }

            string[] stateIssues = [.. common, .. views?.Check(inspection.Views, state: true) ?? ["Missing state audit."]];
            string[] themeIssues =
            [
                .. common,
                .. inspection.Issues.Except(unresolved, StringComparer.Ordinal),
                .. views?.Check(inspection.Views, state: false) ?? ["Missing theme audit."],
            ];
            JsonObject axes = component["axes"]!.AsObject();
            List<string> granted = [];
            foreach (string name in _compositionAxes)
            {
                bool platform = name == "platform";

                // A view-only run must not rewrite existing platform conclusions, or vice versa.
                if (platform ? platformReceipt is null : views is null)
                {
                    continue;
                }

                JsonObject axis = axes[name]!.AsObject();
                string status = CompositionEvidence.ReadString(axis, "status");
                string oldNote = CompositionEvidence.ReadString(axis, "note");
                bool previousComposition = oldNote.StartsWith(CreditPrefix, StringComparison.Ordinal)
                    || oldNote.StartsWith(StalePrefix, StringComparison.Ordinal);
                bool eligible = name switch
                {
                    "platform" => decision.PlatformIssues.Count == 0 && proofs.PlatformEvidence.Count > 0,
                    "behavioralState" => stateIssues.Length == 0,
                    "themingAndColor" => themeIssues.Length == 0,
                    _ => false,
                };
                if (!eligible)
                {
                    if (status == "verified" && previousComposition)
                    {
                        axis["status"] = "partial";
                        axis["note"] = StalePrefix + oldNote;
                    }

                    continue;
                }

                if (status == "notApplicable" || (status == "verified" && !previousComposition))
                {
                    continue;
                }

                string[] evidence = platform ? [.. proofs.PlatformEvidence]
                    : needsNative ? [reportPath, .. views!.Evidence, nativeReview!]
                    : [reportPath, .. views!.Evidence];
                evidence = [.. evidence.Select(path => Path.GetRelativePath(repository, CompositionEvidence.Resolve(repository, path)).Replace('\\', '/'))];
                string[] previousEvidence = CompositionEvidence.ReadStrings(axis, "evidence");
                string[] platforms = platform ? _platforms : ["windows", "linux"];
                string proof = CreditPrefix + name switch
                {
                    "platform" => "the Linux suite and the Windows, X11, Wayland and Flatpak runtime smokes.",
                    "behavioralState" => "Windows and Linux state checks on the realized controls in each mapped view.",
                    _ => "source inspection and Windows and Linux renders in light, dark and custom themes.",
                };
                if (status == "verified" && oldNote.StartsWith(proof, StringComparison.Ordinal)
                    && evidence.All(path => previousEvidence.Contains(path, StringComparer.Ordinal)))
                {
                    continue;
                }

                string baselineNote = oldNote;
                if (previousComposition)
                {
                    if (baselineNote.StartsWith(StalePrefix, StringComparison.Ordinal))
                    {
                        baselineNote = baselineNote[StalePrefix.Length..];
                    }

                    int proofEnd = baselineNote.IndexOf(". ", StringComparison.Ordinal);
                    baselineNote = proofEnd >= 0 ? baselineNote[(proofEnd + 2)..] : string.Empty;
                }

                axis["status"] = "verified";
                axis["verifiedOn"] = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                axis["commit"] = commit;
                axis["evidence"] = MakeArray(previousEvidence.Concat(evidence).Distinct(StringComparer.Ordinal));
                axis["platforms"] = MakeArray(platforms);
                axis["findingCount"] = 0;
                axis["note"] = $"{proof} {baselineNote}".TrimEnd();
                granted.Add(name);
            }

            component["complete"] = _axisNames.All(axis => CompositionEvidence.ReadString(axes[axis]!.AsObject(), "status") is "verified" or "notApplicable");
            decisions.Add(new CompositionRow(source, twin, decision.Families, decision.ViewIssues, decision.PlatformIssues,
                granted, inspection, stateIssues, themeIssues, needsNative));
        }

        CompositionResult result = new(commit, familyManifest, proofs.PlatformEvidence, [.. proofs.VerifiedFamilies.Order(StringComparer.Ordinal)], decisions);
        Write(CompositionEvidence.Resolve(repository, reportPath), JsonSerializer.Serialize(result, _jsonOptions) + "\n");
        if (apply)
        {
            string updated = CompositionLedgerFile.Update(originalLedger, components, _compositionAxes, _jsonOptions);
            if (updated != originalLedger)
            {
                Write(resolvedLedger, updated);
            }
        }

        return result;

        (string[] Original, string[] Twin) ReadParts(JsonObject row)
        {
            string report = CompositionEvidence.ReadString(row, "report");
            JsonObject source = CompositionEvidence.Load(repository, Path.Combine(inventoryDirectory, report));
            return (Paths(source["original"]!.AsObject()), Paths(source["twin"]!.AsObject()));

            string[] Paths(JsonObject side)
            {
                string root = CompositionEvidence.ReadString(side, "root");
                return
                [
                    .. side["parts"]!.AsArray().Cast<JsonObject>()
                        .Select(part => Path.GetRelativePath(repository, CompositionEvidence.Resolve(repository,
                            Path.Combine(root, CompositionEvidence.ReadString(part, "path")))).Replace('\\', '/')),
                ];
            }
        }
    }

    private static JsonArray MakeArray(IEnumerable<string> values) => new([.. values.Select(value => JsonValue.Create(value))]);

    private static void Write(string path, string content)
    {
        string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException($"Missing directory for {path}.");
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

// parity-scaffolding: Carries the parity composition assessment.
internal sealed record CompositionResult(
    string AnalyzedCommit,
    string FamilyManifest,
    IReadOnlyList<string> PlatformEvidence,
    IReadOnlyList<string> VerifiedFamilies,
    IReadOnlyList<CompositionRow> Components);

// parity-scaffolding: Carries the parity composition assessment.
internal sealed record CompositionRow(
    string Source,
    string Twin,
    IReadOnlyList<string> Families,
    IReadOnlyList<string> ViewIssues,
    IReadOnlyList<string> PlatformIssues,
    IReadOnlyList<string> Credits,
    ThemeInspection Theme,
    string[] StateIssues,
    string[] ThemeIssues,
    bool RequiresNativeReview);
