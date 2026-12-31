using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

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
        string ownershipPath = Path.Combine(Path.GetDirectoryName(familyManifest) ?? ".", "state-ownership.json").Replace('\\', '/');
        JsonObject ownership = File.Exists(CompositionEvidence.Resolve(repository, ownershipPath))
            ? CompositionEvidence.Load(repository, ownershipPath) : [];

        string paintPath = Path.Combine(Path.GetDirectoryName(familyManifest) ?? ".", "reviewed-paint.json").Replace('\\', '/');
        JsonObject paint = File.Exists(CompositionEvidence.Resolve(repository, paintPath))
            ? CompositionEvidence.Load(repository, paintPath) : [];

        // The inventory has no type comparison for exact links. Include their declarations in collision checks.
        HashSet<string> uniqueTypes = UniqueConsumerTypes(parts.Keys, mappings.Values.SelectMany(row => CompositionEvidence.ReadStrings(row, "typeNames")));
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
                if (!File.Exists(resolved) && path == twin
                    && CompositionEvidence.ReadString(mapping, "analysisStatus") == "linkedExact"
                    && HasCompileLink(repository, source, twin))
                {
                    // The sequence points in the assembly refer to the physical file, not its logical project name.
                    files.Add(source, File.ReadAllText(CompositionEvidence.Resolve(repository, source)));
                }
                else if (File.Exists(resolved))
                {
                    files.Add(path, File.ReadAllText(resolved));
                }
                else
                {
                    unresolved.Add($"{path} could not be inspected.");
                }
            }

            if (CompositionEvidence.ReadString(mapping, "analysisStatus") == "unsupported"
                && !HasCompleteHost(files, parts)
                && !(files.Count == 1 && twin.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                     && files.TryGetValue(twin, out string? text) && CompositionEligibility.IsSelfContainedDeclaration(text)))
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
            if (inspection.Issues.Length > 0)
            {
                inspection = ReviewedPaint.Apply(inspection, files, paint, path =>
                {
                    string resolved = CompositionEvidence.Resolve(repository, path);
                    return File.Exists(resolved) ? File.ReadAllText(resolved) : null;
                });
            }

            byte[]? linkedImage = source == twin && twin.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && CompositionEvidence.ReadString(mapping, "analysisStatus") == "linkedExact" && files.ContainsKey(twin)
                ? File.ReadAllBytes(CompositionEvidence.Resolve(repository, twin)) : null;
            CompositionDecision decision = CompositionEligibility.Check(files, proofs.Controls, proofs.VerifiedFamilies, mappedViews, linkedImage);
            decision = decision with
            {
                ViewIssues = [.. decision.ViewIssues, .. unresolved],
                PlatformIssues = [.. decision.PlatformIssues, .. unresolved],
            };
            List<string> nativeIssues = [];
            List<string> layoutIssues = [];
            bool needsNative = false;
            foreach (string view in inspection.Views)
            {
                if (NativePairReview.Required(files[view], inspection.CustomDrawing) || native?.Contains(view) == true)
                {
                    needsNative = true;
                    nativeIssues.AddRange(native?.Check(view) ?? [$"Missing native review of {view}."]);
                }

                layoutIssues.AddRange(native?.LayoutFindings(view) ?? []);
            }

            string[] stateViews = inspection.Views;
            string[] themeViews = inspection.Views;
            string? reason = null;
            if (views is not null && stateViews is [string marker]
                && AbstractViewOwner(marker, files, CompositionEvidence.ReadStrings(mapping, "typeNames")) is string owner)
            {
                // Empty Designer markers on abstract controls have no instance. Require actual derived
                // controls which recorded the base type in both runs and check their rendered frames.
                stateViews = views.Consumers(owner);
                themeViews = stateViews;
            }
            else if (stateViews.Length == 0 && views is not null)
            {
                if (ownership[source] is JsonObject reviewed)
                {
                    string? content = files.GetValueOrDefault(twin);
                    if (content is null && CompositionEvidence.ReadString(mapping, "analysisStatus") == "linkedExact")
                    {
                        content = originals.GetValueOrDefault(source);
                    }

                    // A linked illustration is binary. Decoding it as source can map different bytes to the same text.
                    reason = linkedImage is not null
                        ? StatelessAssetReason(reviewed, linkedImage)
                        : StatelessReason(reviewed, content);

                    // Stateless helpers can still supply theme values to a measured consumer.
                    if (reason is not null && !inspection.CustomDrawing
                        && CompositionEvidence.ReadStrings(mapping, "typeNames") is [string helper])
                    {
                        themeViews = views.Consumers(helper);
                    }
                }
                else if (CompositionEvidence.ReadStrings(mapping, "typeNames") is [_, _, ..] names)
                {
                    // Multiple declarations must have a common measured owner, including translation
                    // and extension classes. Never infer an entire source file from a single short name.
                    stateViews = CommonConsumers(names, views.Consumers);
                    if (!inspection.CustomDrawing)
                    {
                        themeViews = stateViews;
                    }
                }
                else if (CompositionEvidence.ReadStrings(mapping, "typeNames") is [string fullName]
                    && uniqueTypes.Contains(fullName.Split('.').Last()))
                {
                    stateViews = views.Consumers(fullName);
                    if (stateViews.Length == 0)
                    {
                        stateViews = views.Consumers(fullName.Split('.').Last());
                    }

                    if (!inspection.CustomDrawing)
                    {
                        // The same measured scope must also render in all three palettes on both systems.
                        themeViews = stateViews;
                    }
                }
            }

            if (inspection.CustomDrawing && inspection.Views.Length == 0 && stateViews.Length > 0)
            {
                // Require an explicit native pair for the renderer in a measured consumer.
                // All its measured consumers must also pass the three headless palettes.
                needsNative = true;
                themeViews = stateViews;
                string[] reviewed = [.. stateViews.Where(view => native?.ShowsDrawing(view, source) == true)];
                if (reviewed.Length == 0)
                {
                    nativeIssues.Add($"Missing native review showing {source} in a measured consumer.");
                }

                foreach (string view in reviewed)
                {
                    nativeIssues.AddRange(native!.Check(view));
                    layoutIssues.AddRange(native.LayoutFindings(view));
                }
            }

            string[] stateIssues = reason is not null ? [] :
                [.. unresolved, .. views?.Check(stateViews, state: true) ?? ["Missing state audit."]];
            string[] themeIssues =
            [
                .. unresolved,
                .. nativeIssues,
                .. inspection.Issues.Except(unresolved, StringComparer.Ordinal),
                .. views?.Check(themeViews, state: false) ?? ["Missing theme audit."],
            ];
            JsonObject axes = component["axes"]!.AsObject();
            if (layoutIssues.Count > 0 && axes["visual"] is JsonObject visual
                && CompositionEvidence.ReadString(visual, "status") == "verified")
            {
                visual["status"] = "partial";
                visual["findingCount"] = layoutIssues.Count;
                visual["note"] = string.Join(" ", layoutIssues);
                visual["evidence"] = MakeArray(CompositionEvidence.ReadStrings(visual, "evidence").Append(nativeReview!).Distinct(StringComparer.Ordinal));
            }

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
                if (name == "behavioralState" && reason is not null)
                {
                    if (status != "notApplicable" || oldNote != reason)
                    {
                        axis["status"] = "notApplicable";
                        axis["note"] = reason;
                        axis["verifiedOn"] = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        axis["commit"] = commit;
                        axis["platforms"] = new JsonArray();
                        axis["evidence"] = MakeArray([ownershipPath, reportPath]);
                        axis["findingCount"] = 0;
                        granted.Add(name);
                    }

                    continue;
                }

                if (name == "behavioralState" && status == "notApplicable"
                    && CompositionEvidence.ReadStrings(axis, "evidence").Contains(ownershipPath, StringComparer.Ordinal))
                {
                    throw new InvalidDataException($"The state ownership review no longer applies to {source}.");
                }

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
                    : needsNative && name == "themingAndColor" ? [reportPath, .. views!.Evidence, nativeReview!]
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

                if (name == "behavioralState" && baselineNote.StartsWith(LedgerRunner.UnmeasuredState, StringComparison.OrdinalIgnoreCase))
                {
                    baselineNote = baselineNote[LedgerRunner.UnmeasuredState.Length..].TrimStart();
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
                granted, inspection, stateIssues, themeIssues, needsNative, stateViews, themeViews, reason, [.. layoutIssues], decision.PlatformSites));
        }

        CompositionResult result = new(commit, familyManifest, proofs.PlatformEvidence, [.. proofs.VerifiedFamilies.Order(StringComparer.Ordinal)], decisions);
        Write(CompositionEvidence.Resolve(repository, reportPath), JsonSerializer.Serialize(result, _jsonOptions) + "\n");
        if (apply)
        {
            string updated = CompositionLedgerFile.Update(originalLedger, components, [.. _compositionAxes, "visual"], _jsonOptions);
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

    internal static string[] CommonConsumers(string[] names, Func<string, string[]> resolve)
        => [.. names.Select(resolve).Aggregate((left, right) => [.. left.Intersect(right, StringComparer.Ordinal)])];

    internal static string? AbstractViewOwner(string view, IReadOnlyDictionary<string, string> files, IEnumerable<string> names)
    {
        if (!files.TryGetValue(view, out string? markup) || !files.TryGetValue(view + ".cs", out string? code))
        {
            return null;
        }

        XElement? root = ReadRoot(markup);
        if (root?.Name != XName.Get("UserControl", "https://github.com/avaloniaui") || root.HasElements
            || root.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration) || !string.IsNullOrWhiteSpace(root.Value))
        {
            return null;
        }

        string filename = Path.GetFileNameWithoutExtension(view);
        ClassDeclarationSyntax[] declarations = [.. CSharpSyntaxTree.ParseText(code).GetRoot().DescendantNodes()
            .OfType<ClassDeclarationSyntax>().Where(declaration => declaration.Identifier.ValueText == filename
                && declaration.Modifiers.Any(token => token.RawKind == (int)SyntaxKind.AbstractKeyword))];
        if (declarations is not [var declaration] || declaration.Parent is not BaseNamespaceDeclarationSyntax ns)
        {
            return null;
        }

        string type = $"{ns.Name}.{filename}";
        return names.Contains(type, StringComparer.Ordinal) ? type : null;
    }

    internal static bool HasCompleteHost(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyDictionary<string, (string[] Original, string[] Twin)> parts)
    {
        // A control absorbed into its form can have no separate type. Require the exact complete
        // form partial set from the inventory, including both the view and its code-behind.
        if (files.Keys.Where(path => path.EndsWith(".axaml", StringComparison.Ordinal)).ToArray() is not [string view]
            || !files.ContainsKey(view + ".cs"))
        {
            return false;
        }

        string? type = ReadRoot(files[view])?.Attribute(XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
        return type is not null && parts.TryGetValue(type, out var host)
            && host.Twin.ToHashSet(StringComparer.Ordinal).SetEquals(files.Keys);
    }

    private static XElement? ReadRoot(string markup)
    {
        try
        {
            return XDocument.Parse(markup).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    internal static HashSet<string> UniqueConsumerTypes(IEnumerable<string> comparedTypes, IEnumerable<string> mappedTypes)
        => comparedTypes.Union(mappedTypes, StringComparer.Ordinal)
            .GroupBy(type => type.Split('.').Last(), StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);

    internal static bool HasCompileLink(string repository, string source, string twin)
    {
        string original = CompositionEvidence.Resolve(repository, source);
        string logical = CompositionEvidence.Resolve(repository, twin);
        if (!File.Exists(original) || !source.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string root = Path.GetFullPath(repository);
        for (DirectoryInfo? directory = Directory.GetParent(logical); directory is not null && directory.FullName != root; directory = directory.Parent)
        {
            if (!directory.Exists)
            {
                continue;
            }

            string[] projects = Directory.GetFiles(directory.FullName, "*.csproj");
            if (projects.Length == 0)
            {
                continue;
            }

            if (projects.Length != 1)
            {
                return false;
            }

            XElement project = XDocument.Load(projects[0]).Root!;
            return project.Elements("ItemGroup").Where(group => group.Attribute("Condition") is null)
                .SelectMany(group => group.Elements("Compile"))
                .Any(item => item.Attribute("Condition") is null && item.Attribute("Exclude") is null
                    && Matches(item.Attribute("Include"), original) && Matches(item.Attribute("Link"), logical));

            bool Matches(XAttribute? attribute, string path) =>
                attribute is not null && Path.GetFullPath(attribute.Value.Replace('\\', '/'), directory.FullName) == path;
        }

        return false;
    }

    internal static string StatelessReason(JsonObject reviewed, string? content)
        => StatelessAssetReason(reviewed, content is null ? null : Encoding.UTF8.GetBytes(content.ReplaceLineEndings("\n")));

    internal static string StatelessAssetReason(JsonObject reviewed, byte[]? bytes)
    {
        string reason = CompositionEvidence.ReadString(reviewed, "reason");
        if (string.IsNullOrWhiteSpace(reason) || bytes is null
            || !Convert.ToHexString(SHA256.HashData(bytes))
                .Equals(CompositionEvidence.ReadString(reviewed, "sha256"), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Missing or outdated state ownership review: {reason}");
        }

        return reason;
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
    bool RequiresNativeReview,
    string[] StateViews,
    string[] ThemeViews,
    string? StateNotApplicable,
    string[] LayoutIssues,
    IReadOnlyList<PlatformSite> PlatformSites);
