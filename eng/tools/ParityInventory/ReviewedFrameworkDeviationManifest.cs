using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Loads exact, reviewed framework adaptations without providing wildcard suppression.
internal sealed class ReviewedFrameworkDeviationManifest
{
    private const int CurrentSchemaVersion = 4;
    private const string WinFormsOnlyReason = "winFormsOnly";
    private const string NativeEquivalentReason = "nativeEquivalent";
    private const string NativeDefaultReason = "nativeDefault";
    private const string DesignerLifecycleReason = "designerLifecycle";
    private const string OwnerDeferredReason = "ownerDeferred";

    private readonly IReadOnlyList<ReviewedFrameworkDeviationEntry> _entries;
    private readonly Dictionary<string, MappingReview> _mappingReviews = new(StringComparer.Ordinal);

    private ReviewedFrameworkDeviationManifest(IReadOnlyList<ReviewedFrameworkDeviationEntry> entries)
    {
        _entries = entries;
    }

    public static ReviewedFrameworkDeviationManifest Empty { get; } = new([]);

    public static ReviewedFrameworkDeviationManifest Read(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Empty;
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        int schemaVersion = root.GetProperty("schemaVersion").GetInt32();
        if (schemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Framework-adaptation manifest '{path}' has schema {schemaVersion}; expected {CurrentSchemaVersion}.");
        }

        List<ReviewedFrameworkDeviationEntry> entries = [];
        foreach ((JsonElement element, JsonElement shared) in ReadFindingEntries(root))
        {
            ReviewedFrameworkDeviationEntry entry = new(
                Require(element, "typeName"),
                Require(shared, "code"),
                Require(element, "path"),
                Optional(shared, "category"),
                Optional(element, "originalPart"),
                Optional(element, "originalAccessibility"),
                Optional(element, "originalSignature"),
                Optional(shared, "originalValue"),
                Optional(element, "twinPart"),
                Optional(element, "twinAccessibility"),
                Optional(element, "twinSignature"),
                Optional(element, "twinValue"),
                Optional(shared, "reason"),
                Optional(element, "targetMember"),
                Optional(element, "targetText"),
                Optional(element, "targetTypeName"),
                OptionalInt(element, "targetCommentOrder"),
                Optional(element, "nativeImplementation"),
                Optional(element, "nativeTest"),
                Require(shared, "rationale"));
            if (entry.Reason == WinFormsOnlyReason
                && (entry.Code != "member.missing" || entry.Category is not (null or "members") || entry.IsCommentDeviation))
            {
                throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' uses winFormsOnly, which requires a missing original member.");
            }

            if (entry.Reason == NativeEquivalentReason)
            {
                ValidateNativeEquivalent(entry, path);
            }
            else if (entry.Reason == OwnerDeferredReason)
            {
                if ((entry.Category, entry.Code) is not ((null or "members", "member.missing") or ("settings", "setting.missing"))
                    || entry.IsCommentDeviation)
                {
                    throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' uses ownerDeferred for an unsupported finding.");
                }

                NativeEquivalentEvidence.Validate(path, entry.Identity, entry.NativeImplementation, entry.NativeTest);
            }
            else if (entry.NativeImplementation is not null || entry.NativeTest is not null)
            {
                throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' has evidence links outside a nativeEquivalent or ownerDeferred pin.");
            }

            if (entry.Reason == DesignerLifecycleReason && !IsUnusedDesignerFieldEntry(entry))
            {
                throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' uses designerLifecycle, which requires a missing private Designer field.");
            }

            if (entry.IsCommentDeviation)
            {
                ValidateCommentEntry(entry);
            }
            else if (entry.IsMemberDeviation)
            {
                ValidateMemberEntry(entry);
            }
            else
            {
                ValidateExactFindingEntry(entry);
            }

            entries.Add(entry);
        }

        string? duplicate = entries.GroupBy(entry => entry.Identity, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new InvalidDataException($"Framework-adaptation manifest contains duplicate '{duplicate}'.");
        }

        ReviewedFrameworkDeviationManifest result = new(entries);
        if (root.TryGetProperty("mappingReviews", out JsonElement reviews))
        {
            foreach (JsonElement review in reviews.EnumerateArray())
            {
                string source = Require(review, "source");
                MappingReview entry = new(Require(review, "twin"), Require(review, "sourceSha256"),
                    Require(review, "twinSha256"), Require(review, "rationale"));
                if (!result._mappingReviews.TryAdd(source, entry))
                {
                    throw new InvalidDataException($"Duplicate structural review for {source}.");
                }
            }
        }

        return result;
    }

    // The type sweep cannot compare positional records or a removed WinForms type with its native replacement.
    // Pin both files and preserve the unsupported analysis status and every finding in the functional report.
    internal void ValidateMappingReviews(IList<SweepMappingResult> mappings)
    {
        foreach ((string source, MappingReview review) in _mappingReviews)
        {
            SweepMappingResult? row = mappings.SingleOrDefault(mapping => mapping.Source == source);
            if (row is null || row.Twin != review.Twin || row.AnalysisStatus != "unsupported"
                || row.TotalDifferenceCount != 0 || !Matches(source, review.SourceSha256) || !Matches(row.Twin, review.TwinSha256))
            {
                throw new InvalidDataException($"Missing or outdated structural review for {source}.");
            }

            mappings[mappings.IndexOf(row)] = row with { Note = $"{row.Note} Structural adaptation reviewed. {review.Rationale}".Trim() };
        }

        static bool Matches(string path, string digest) => File.Exists(path)
            && Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n"))))
                .Equals(digest, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<(JsonElement Entry, JsonElement Shared)> ReadFindingEntries(JsonElement root)
    {
        foreach (JsonElement element in root.GetProperty("deviations").EnumerateArray())
        {
            yield return (element, element);
        }

        if (!root.TryGetProperty("nativeDefaults", out JsonElement groups))
        {
            yield break;
        }

        foreach (JsonElement group in groups.EnumerateArray())
        {
            JsonElement findings = group.GetProperty("findings");
            if (Require(group, "reason") != NativeDefaultReason
                || Require(group, "category") != "designer-properties"
                || Require(group, "code") != "designer-property.missing"
                || findings.GetArrayLength() == 0)
            {
                throw new InvalidDataException("A group must name a native Designer default and list its exact findings.");
            }

            foreach (JsonElement finding in findings.EnumerateArray())
            {
                yield return (finding, group);
            }
        }
    }

    public InventoryComparison Apply(
        string typeName,
        SourceInventory original,
        SourceInventory twin,
        InventoryComparison comparison,
        ISet<string>? appliedEntries = null)
    {
        List<FunctionalFinding> findings = [.. comparison.Findings];
        List<AcceptedFrameworkDeviation> deviations = [.. comparison.AcceptedFrameworkDeviations];
        IReadOnlyList<MemberMatch> memberMatches = InventoryComparer.GetMemberMatches(original, twin);
        foreach (ReviewedFrameworkDeviationEntry entry in _entries.Where(entry => entry.TypeName == typeName))
        {
            if (entry.IsCommentDeviation)
            {
                ApplyCommentFinding(entry, original, twin, findings, deviations, appliedEntries);
                continue;
            }

            if (!entry.IsMemberDeviation)
            {
                ApplyExactFinding(entry, original, twin, findings, deviations, appliedEntries);
                continue;
            }

            FunctionalFinding[] matches = findings.Where(finding =>
                finding.Category == "members"
                && finding.Code == entry.Code
                && finding.Path == entry.Path).ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidDataException(
                    $"Reviewed adaptation '{entry.Identity}' is stale: expected one live finding, found {matches.Length}.");
            }

            string memberKey = entry.Path["member/".Length..];
            if (entry.MemberDetailSuffix is { } suffix)
            {
                memberKey = memberKey[..^suffix.Length];
            }

            MemberMatch[] matchedMembers = memberMatches
                .Where(match => match.Key == memberKey).ToArray();
            MemberEntry[] members = matchedMembers.Select(match =>
                    entry.Code == "member.missing" ? match.Original : match.Twin)
                .OfType<MemberEntry>().ToArray();
            if (members.Length != 1)
            {
                throw new InvalidDataException(
                    $"Reviewed adaptation '{entry.Identity}' is ambiguous: expected one "
                    + $"{(entry.Code == "member.missing" ? "original" : "twin")} member, found {members.Length}.");
            }

            MemberEntry member = members[0];
            string? expectedPart = entry.Code == "member.missing" ? entry.OriginalPart : entry.TwinPart;
            string? expectedAccessibility = entry.Code == "member.missing"
                ? entry.OriginalAccessibility
                : entry.TwinAccessibility;
            string? expectedSignature = entry.Code == "member.missing"
                ? entry.OriginalSignature
                : entry.TwinSignature;
            if (member.Part != expectedPart
                || member.Accessibility != expectedAccessibility
                || member.Signature != expectedSignature)
            {
                throw new InvalidDataException(
                    $"Reviewed adaptation '{entry.Identity}' drifted. Expected '{expectedPart}' / "
                    + $"'{expectedAccessibility}' / '{expectedSignature}', found '{member.Part}' / "
                    + $"'{member.Accessibility}' / '{member.Signature}'.");
            }

            if (entry.Reason == WinFormsOnlyReason && !member.IsWinFormsOnlyCandidate)
            {
                throw new InvalidDataException(
                    $"Reviewed adaptation '{entry.Identity}' is outside the approved WinForms-only source categories.");
            }

            if (entry.Reason == DesignerLifecycleReason && !DesignerFieldReview.IsUnused(original, typeName, member))
            {
                throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' must be allocated and unused outside Designer initialization.");
            }

            MemberEntry? originalMember = entry.Code == "member.missing" ? member : null;
            MemberEntry? twinMember = entry.Code == "member.missing" ? null : member;
            if (entry.MemberDetailSuffix is not null)
            {
                MemberEntry[] originalMembers = matchedMembers.Select(match => match.Original).OfType<MemberEntry>().ToArray();
                if (originalMembers.Length != 1)
                {
                    throw new InvalidDataException(
                        $"Reviewed adaptation '{entry.Identity}' is ambiguous: expected one original member, found {originalMembers.Length}.");
                }

                originalMember = originalMembers[0];
                if (originalMember.Part != entry.OriginalPart
                    || originalMember.Accessibility != entry.OriginalAccessibility
                    || originalMember.Signature != entry.OriginalSignature)
                {
                    throw new InvalidDataException(
                        $"Reviewed adaptation '{entry.Identity}' source drifted. Expected '{entry.OriginalPart}' / "
                        + $"'{entry.OriginalAccessibility}' / '{entry.OriginalSignature}', found '{originalMember.Part}' / "
                        + $"'{originalMember.Accessibility}' / '{originalMember.Signature}'.");
                }
            }

            findings.Remove(matches[0]);
            deviations.Add(new AcceptedFrameworkDeviation
            {
                Category = "members",
                Code = entry.Code,
                Path = entry.Path,
                OriginalPart = originalMember?.Part ?? "(no WinForms member)",
                TwinPart = twinMember?.Part ?? "(no Avalonia member)",
                Reason = entry.Reason,
                Rationale = entry.Rationale,
                NativeImplementation = entry.NativeImplementation,
                NativeTest = entry.NativeTest,
                OriginalValue = originalMember is null ? null : $"{originalMember.Accessibility} {originalMember.Signature}",
                TwinValue = twinMember is null ? null : $"{twinMember.Accessibility} {twinMember.Signature}"
            });
            appliedEntries?.Add(entry.Identity);
        }

        return comparison with
        {
            Findings = findings,
            AcceptedFrameworkDeviations = deviations
                .OrderBy(deviation => deviation.Category, StringComparer.Ordinal)
                .ThenBy(deviation => deviation.Code, StringComparer.Ordinal)
                .ThenBy(deviation => deviation.Path, StringComparer.Ordinal)
                .ToArray()
        };
    }

    private static void ValidateNativeEquivalent(ReviewedFrameworkDeviationEntry entry, string manifestPath)
    {
        bool supportedFinding = (entry.Category, entry.Code) is
            (null or "members", "member.missing" or "member.accessibility" or "member.signature")
            or ("events", "event.wiring.missing" or "event.handler.missing")
            or ("designer-properties", "designer-property.missing" or "designer-property.value")
            or ("settings", "setting.missing" or "setting.extra")
            or ("structure", "partial.missing")
            or ("comments", "comment.missing" or "comment.changed");
        if (!supportedFinding || (entry.IsCommentDeviation && entry.Category != "comments"))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' uses nativeEquivalent for an unsupported finding.");
        }

        NativeEquivalentEvidence.Validate(manifestPath, entry.Identity, entry.NativeImplementation, entry.NativeTest);
    }

    private static void ValidateCommentEntry(ReviewedFrameworkDeviationEntry entry)
    {
        bool isComment = entry.Category == "comments"
            && entry.Code is "comment.missing" or "comment.drifted" or "comment.changed"
            && entry.Path.StartsWith("comment/", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(entry.OriginalPart)
            && entry.OriginalValue is not null
            && (entry.OriginalValue.Length == 0 || !string.IsNullOrWhiteSpace(entry.OriginalValue))
            && entry.OriginalAccessibility is null && entry.OriginalSignature is null
            && entry.TwinAccessibility is null && entry.TwinSignature is null;
        bool isAbsent = ((entry.Code is "comment.missing" or "comment.drifted" && entry.Reason == "codeAbsent")
                || (entry.Code == "comment.missing" && entry.Reason == NativeEquivalentReason))
            && !string.IsNullOrWhiteSpace(entry.OriginalValue)
            && entry.TwinPart is null
            && (entry.Code == "comment.missing" ? entry.TwinValue is null : entry.TwinValue == entry.OriginalValue)
            && entry.TargetMember is null && entry.TargetText is null
            && entry.TargetTypeName is null && entry.TargetCommentOrder is null;
        bool isMoved = entry.Code is "comment.missing" or "comment.drifted" && entry.Reason == "codeMoved"
            && !string.IsNullOrWhiteSpace(entry.TwinPart)
            && !string.IsNullOrWhiteSpace(entry.TargetMember) && entry.TargetMember != "$type"
            && (entry.TargetText is null || !string.IsNullOrWhiteSpace(entry.TargetText)
                || (entry.OriginalValue == "" && entry.TargetText == ""))
            && (entry.TargetTypeName is null || !string.IsNullOrWhiteSpace(entry.TargetTypeName))
            && (entry.TargetCommentOrder is null || entry.TargetCommentOrder >= 0)
            && (entry.OriginalValue?.Length != 0 || (entry.TargetCommentOrder is not null && entry.TargetText is null or ""))
            && (entry.Code == "comment.missing" ? entry.TwinValue is null : entry.TwinValue == entry.OriginalValue);
        bool isAdapted = entry.Reason is "adaptedMinimal" or NativeEquivalentReason && entry.Code == "comment.changed"
            && !string.IsNullOrWhiteSpace(entry.OriginalValue)
            && !string.IsNullOrWhiteSpace(entry.TwinPart) && !string.IsNullOrWhiteSpace(entry.TwinValue)
            && entry.TwinValue != entry.OriginalValue && entry.TargetMember is null && entry.TargetText is null
            && entry.TargetTypeName is null && entry.TargetCommentOrder is null;
        if (!isComment || (!isAbsent && !isMoved && !isAdapted))
        {
            throw new InvalidDataException(
                $"Reviewed comment adaptation '{entry.Identity}' must pin an exact handwritten comment with its reviewed reason and source facts.");
        }
    }

    private static void ApplyCommentFinding(
        ReviewedFrameworkDeviationEntry entry,
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings,
        List<AcceptedFrameworkDeviation> deviations,
        ISet<string>? appliedEntries)
    {
        FunctionalFinding[] matches = findings.Where(finding => finding.Category == entry.Category
            && finding.Code == entry.Code && finding.Path == entry.Path
            && finding.OriginalValue == entry.OriginalValue && finding.TwinValue == entry.TwinValue).ToArray();
        CommentEntry[] sourceComments = original.Comments.Where(comment => comment.Part == entry.OriginalPart
            && CommentInventoryComparer.GetPath(comment) == entry.Path && comment.Text == entry.OriginalValue).ToArray();
        if (matches.Length != 1 || sourceComments.Length != 1)
        {
            throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' is stale or drifted: expected one exact live finding and source comment.");
        }

        SourceInventory destination = twin;
        if (entry.Reason == "codeMoved" && entry.TargetTypeName is string targetType)
        {
            string part = entry.TwinPart ?? throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' has no destination part.");
            string root = Path.GetFullPath(twin.Root);
            string file = Path.GetFullPath(Path.Combine(root, part));
            IEnumerable<string> destinationRoots = twin.Parts
                .Select(sourcePart => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, sourcePart.Path)))!)
                .Prepend(root)
                .Distinct(StringComparer.Ordinal);
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || !destinationRoots.Any(destinationRoot =>
                {
                    string relative = Path.GetRelativePath(destinationRoot, file);
                    return !Path.IsPathRooted(relative) && !relative.Split(Path.DirectorySeparatorChar).Contains("..")
                        && Directory.EnumerateFiles(destinationRoot, "*", SearchOption.AllDirectories)
                            .Any(candidate => Path.GetRelativePath(root, candidate).Replace('\\', '/') == part);
                }))
            {
                throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' has an invalid destination part.");
            }

            try
            {
                destination = SourceInventoryReader.ReadFiles(root, targetType, new HashSet<string>(), isTwin: true, [file]);
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' destination type '{targetType}' or part '{part}' drifted.", exception);
            }
        }

        if (entry.Reason == "codeMoved" && destination.Comments.Count(comment => comment.Part == entry.TwinPart
                && comment.Anchor == entry.TargetMember && comment.Text == (entry.TargetText ?? entry.OriginalValue)
                && (entry.TargetCommentOrder is null || comment.Order == entry.TargetCommentOrder)) != 1)
        {
            throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' target member, part or comment drifted.");
        }

        if (entry.Code == "comment.changed" && matches[0].TwinPart != entry.TwinPart)
        {
            throw new InvalidDataException($"Reviewed comment adaptation '{entry.Identity}' twin part drifted.");
        }

        findings.Remove(matches[0]);
        deviations.Add(new AcceptedFrameworkDeviation
        {
            Category = entry.Category!,
            Code = entry.Code,
            Path = entry.Path,
            OriginalPart = entry.OriginalPart!,
            TwinPart = entry.TwinPart ?? "(code absent from twin type)",
            OriginalValue = entry.OriginalValue,
            TwinValue = entry.TwinValue,
            Rationale = entry.Rationale,
            Reason = entry.Reason,
            NativeImplementation = entry.NativeImplementation,
            NativeTest = entry.NativeTest,
            TargetMember = entry.TargetMember,
            TargetTypeName = entry.TargetTypeName,
            TargetCommentOrder = entry.TargetCommentOrder,
            TargetText = entry.Reason == "codeMoved" ? entry.TargetText ?? entry.OriginalValue : null
        });
        appliedEntries?.Add(entry.Identity);
    }

    private static void ValidateMemberEntry(ReviewedFrameworkDeviationEntry entry)
    {
        if (!entry.Path.StartsWith("member/", StringComparison.Ordinal)
            || (entry.MemberDetailSuffix is { } suffix && !entry.Path.EndsWith(suffix, StringComparison.Ordinal))
            || (entry.Code == "member.accessibility" && entry.Reason != NativeEquivalentReason))
        {
            throw new InvalidDataException(
                $"Reviewed adaptation '{entry.Identity}' is not an exact supported member finding.");
        }

        bool requiresOriginal = entry.Code == "member.missing" || entry.MemberDetailSuffix is not null;
        bool requiresTwin = entry.Code == "member.extra" || entry.MemberDetailSuffix is not null;
        bool hasOriginal = entry.OriginalPart is not null
            || entry.OriginalAccessibility is not null
            || entry.OriginalSignature is not null;
        bool hasTwin = entry.TwinPart is not null
            || entry.TwinAccessibility is not null
            || entry.TwinSignature is not null;
        if ((requiresOriginal
             && (entry.OriginalPart is null
                || entry.OriginalAccessibility is null
                || entry.OriginalSignature is null))
            || (requiresTwin
                && (entry.TwinPart is null
                    || entry.TwinAccessibility is null
                    || entry.TwinSignature is null))
            || (!requiresOriginal && hasOriginal)
            || (!requiresTwin && hasTwin))
        {
            throw new InvalidDataException(
                $"Reviewed member adaptation '{entry.Identity}' must pin every present member.");
        }

        if (entry.Code == "member.missing"
            && entry.Reason is not (WinFormsOnlyReason or NativeEquivalentReason or DesignerLifecycleReason or OwnerDeferredReason)
            && !IsGeneratedDesignerMember(entry))
        {
            throw new InvalidDataException(
                $"Reviewed missing-member adaptation '{entry.Identity}' is not generated WinForms Designer lifecycle state.");
        }
    }

    private static bool IsUnusedDesignerFieldEntry(ReviewedFrameworkDeviationEntry entry) =>
        entry.Code == "member.missing" && entry.Category is null or "members"
        && !entry.IsCommentDeviation && entry.OriginalPart?.EndsWith(".Designer.cs", StringComparison.Ordinal) == true
        && entry.OriginalAccessibility == "private" && entry.Path.StartsWith("member/field:", StringComparison.Ordinal);

    private static bool IsGeneratedDesignerMember(ReviewedFrameworkDeviationEntry entry) =>
        entry.OriginalPart!.EndsWith(".Designer.cs", StringComparison.Ordinal)
        && (entry.Path, entry.OriginalAccessibility, entry.OriginalSignature) is
            ("member/field:components", "private", "System.ComponentModel.IContainer components")
            or ("member/method:Dispose", "protected", "void Dispose(bool disposing)")
            or ("member/method:InitializeComponent", "private", "void InitializeComponent()");

    private static void ValidateExactFindingEntry(ReviewedFrameworkDeviationEntry entry)
    {
        bool isDesignerComment = entry.Category == "comments"
            && entry.Code == "comment.missing"
            && entry.Path.StartsWith("comment/", StringComparison.Ordinal)
            && entry.Path.Contains(".Designer.cs/", StringComparison.Ordinal)
            && entry.OriginalPart?.EndsWith(".Designer.cs", StringComparison.Ordinal) == true
            && entry.OriginalValue is not null
            && entry.TwinPart is not null
            && entry.TwinValue is null;
        bool isMissingEventWire = entry.Category == "events"
            && entry.Code == "event.wiring.missing"
            && entry.Path.StartsWith("event.wiring/", StringComparison.Ordinal)
            && entry.OriginalPart is not null
            && entry.OriginalValue is not null
            && entry.TwinPart is null
            && entry.TwinValue is null;
        bool isNativeMissingEventHandler = entry.Reason == NativeEquivalentReason && entry.Category == "events"
            && entry.Code == "event.handler.missing"
            && entry.OriginalValue is not null && entry.Path == $"event.handler/{entry.OriginalValue}"
            && entry.OriginalPart is not null && entry.TwinPart is null && entry.TwinValue is null;
        bool isExtraEventWire = entry.Category == "events"
            && entry.Code == "event.wiring.extra"
            && entry.Path.StartsWith("event.wiring/", StringComparison.Ordinal)
            && entry.OriginalPart is null
            && entry.OriginalValue is null
            && entry.TwinPart is not null
            && entry.TwinValue is not null;
        bool isExtraEventHandler = entry.Category == "events"
            && entry.Code == "event.handler.extra"
            && entry.Path.StartsWith("event.handler/", StringComparison.Ordinal)
            && entry.OriginalPart is null
            && entry.OriginalValue is null
            && entry.TwinPart is null
            && entry.TwinValue is not null;
        bool isReviewedSetting = entry.Category == "settings" && entry.Path.StartsWith("setting/", StringComparison.Ordinal)
            && ((entry.Reason is NativeEquivalentReason or OwnerDeferredReason && entry.Code == "setting.missing"
                    && entry.OriginalPart is not null && entry.OriginalValue is not null && entry.TwinPart is null && entry.TwinValue is null)
                || (entry.Reason == NativeEquivalentReason && entry.Code == "setting.extra"
                    && entry.OriginalPart is null && entry.OriginalValue is null && entry.TwinPart is not null && entry.TwinValue is not null));
        bool isNativePartial = entry.Reason == NativeEquivalentReason && entry.Category == "structure"
            && entry.Code == "partial.missing" && entry.Path.StartsWith("part/", StringComparison.Ordinal)
            && entry.OriginalPart is not null && entry.OriginalPart == entry.OriginalValue
            && entry.TwinPart is null && entry.TwinValue is null;
        bool isDesignerProperty = entry.Reason is NativeEquivalentReason or NativeDefaultReason && entry.Category == "designer-properties"
            && entry.Path.StartsWith("designer-property/", StringComparison.Ordinal)
            && entry.OriginalPart?.EndsWith(".Designer.cs", StringComparison.Ordinal) == true && entry.OriginalValue is not null
            && ((entry.Code == "designer-property.missing" && entry.TwinValue is null && entry.TwinPart is null)
                || (entry.Reason == NativeEquivalentReason && entry.Code == "designer-property.value"
                    && entry.TwinValue is not null && entry.TwinPart is not null));
        if (!isDesignerComment && !isMissingEventWire && !isNativeMissingEventHandler && !isExtraEventWire && !isExtraEventHandler
            && !isReviewedSetting && !isNativePartial && !isDesignerProperty)
        {
            throw new InvalidDataException(
                $"Reviewed adaptation '{entry.Identity}' is not an exact supported generated-comment, event, setting, Designer property or partial finding.");
        }
    }

    private static void ApplyExactFinding(
        ReviewedFrameworkDeviationEntry entry,
        SourceInventory original,
        SourceInventory twin,
        List<FunctionalFinding> findings,
        List<AcceptedFrameworkDeviation> deviations,
        ISet<string>? appliedEntries)
    {
        FunctionalFinding[] matches = findings.Where(finding =>
            finding.Category == entry.Category
            && finding.Code == entry.Code
            && finding.Path == entry.Path
            && finding.OriginalValue == entry.OriginalValue
            && finding.TwinValue == entry.TwinValue).ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidDataException(
                $"Reviewed adaptation '{entry.Identity}' is stale or drifted: expected one exact live finding, found {matches.Length}.");
        }

        if (entry.Code == "comment.missing")
        {
            SourcePart[] sourceParts = original.Parts.Where(part => part.Path == entry.OriginalPart).ToArray();
            if (sourceParts.Length != 1 || sourceParts[0].ExpectedTwinPath != entry.TwinPart)
            {
                throw new InvalidDataException(
                    $"Reviewed adaptation '{entry.Identity}' source or expected twin part drifted.");
            }
        }
        else if (entry.Code == "event.wiring.missing"
                 && !ValuePinsPart(entry.OriginalValue!, entry.OriginalPart!))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' original part drifted.");
        }
        else if (entry.Code == "event.handler.missing" && !original.Members.Any(member => member.Kind == "method"
                     && member.Name == entry.OriginalValue && member.Part == entry.OriginalPart && member.ContainingType is null)
                 && !original.EventWiring.Any(wire => wire.Handler == entry.OriginalValue && wire.Part == entry.OriginalPart))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' original handler or part drifted.");
        }
        else if (entry.Code == "event.wiring.extra"
                 && !ValuePinsPart(entry.TwinValue!, entry.TwinPart!))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' twin part drifted.");
        }
        else if (entry.Code == "setting.missing" && !original.Settings.Any(setting =>
                     setting.Part == entry.OriginalPart && setting.ToString() == entry.OriginalValue))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' original setting part drifted.");
        }
        else if (entry.Code == "setting.extra" && !twin.Settings.Any(setting =>
                     setting.Part == entry.TwinPart && setting.ToString() == entry.TwinValue))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' twin setting part drifted.");
        }
        else if (entry.Code == "partial.missing" && !original.Parts.Any(part =>
                     part.Path == entry.OriginalPart && entry.Path == $"part/{part.ExpectedTwinPath}"))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' original or expected twin part drifted.");
        }
        else if (entry.Category == "designer-properties"
                 && (!original.DesignerProperties.Any(property => property.Part == entry.OriginalPart
                         && property.Value == entry.OriginalValue
                         && entry.Path == $"designer-property/{property.Target}.{property.Property}")
                     || (entry.TwinPart is not null && !twin.DesignerProperties.Any(property => property.Part == entry.TwinPart
                         && property.Value == entry.TwinValue
                         && entry.Path == $"designer-property/{property.Target}.{property.Property}"))))
        {
            throw new InvalidDataException($"Reviewed adaptation '{entry.Identity}' authored property part drifted.");
        }

        findings.Remove(matches[0]);
        deviations.Add(new AcceptedFrameworkDeviation
        {
            Category = entry.Category!,
            Code = entry.Code,
            Path = entry.Path,
            OriginalPart = entry.OriginalPart ?? "(no WinForms source fact)",
            TwinPart = entry.TwinPart ?? "(no Avalonia source fact)",
            Rationale = entry.Rationale,
            Reason = entry.Reason,
            NativeImplementation = entry.NativeImplementation,
            NativeTest = entry.NativeTest,
            OriginalValue = entry.OriginalValue,
            TwinValue = entry.TwinValue
        });
        appliedEntries?.Add(entry.Identity);
    }

    private static bool ValuePinsPart(string value, string part) =>
        value.StartsWith($"EventWireEntry {{ Part = {part}, ", StringComparison.Ordinal);

    public void ValidateAllApplied(IReadOnlySet<string> appliedEntries)
    {
        string[] unused = _entries.Select(entry => entry.Identity)
            .Where(identity => !appliedEntries.Contains(identity))
            .ToArray();
        if (unused.Length > 0)
        {
            throw new InvalidDataException(
                $"Framework-adaptation manifest contains unapplied entries: {string.Join(", ", unused)}.");
        }
    }

    private static string Require(JsonElement element, string propertyName)
    {
        string? value = Optional(element, propertyName);
        return !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidDataException($"Framework-adaptation property '{propertyName}' is required.");
    }

    private static string? Optional(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property) || property.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : throw new InvalidDataException($"Framework-adaptation property '{propertyName}' must be a string.");
    }

    private static int? OptionalInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return null;
        }

        return property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out int value)
            ? value
            : throw new InvalidDataException($"Framework-adaptation property '{propertyName}' must be an integer.");
    }

    private sealed record ReviewedFrameworkDeviationEntry(
        string TypeName,
        string Code,
        string Path,
        string? Category,
        string? OriginalPart,
        string? OriginalAccessibility,
        string? OriginalSignature,
        string? OriginalValue,
        string? TwinPart,
        string? TwinAccessibility,
        string? TwinSignature,
        string? TwinValue,
        string? Reason,
        string? TargetMember,
        string? TargetText,
        string? TargetTypeName,
        int? TargetCommentOrder,
        string? NativeImplementation,
        string? NativeTest,
        string Rationale)
    {
        public string Identity => $"{TypeName}/{Code}/{Path}";

        public bool IsMemberDeviation => Code is "member.missing" or "member.extra" || MemberDetailSuffix is not null;

        public string? MemberDetailSuffix => Code switch
        {
            "member.signature" => "/signature",
            "member.partial" => "/part",
            "member.accessibility" => "/accessibility",
            _ => null,
        };

        public bool IsCommentDeviation => (Reason == NativeEquivalentReason && Category == "comments")
            || Reason is not (null or WinFormsOnlyReason or NativeEquivalentReason or DesignerLifecycleReason or OwnerDeferredReason or NativeDefaultReason)
            || TargetMember is not null || TargetText is not null
            || TargetTypeName is not null || TargetCommentOrder is not null;
    }

    private sealed record MappingReview(string Twin, string SourceSha256, string TwinSha256, string Rationale);
}
