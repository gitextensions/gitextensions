using System.Buffers.Binary;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Bind the manual review to both native pairs and the representative checkout.
internal sealed class NativePairReview
{
    private readonly Dictionary<string, string[]> _issues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _layout = new(StringComparer.Ordinal);
    private readonly HashSet<(string View, string Source)> _drawings = [];

    internal NativePairReview(string repository, string path)
    {
        JsonObject report = CompositionEvidence.Load(repository, path);
        CompositionEvidence.CheckRuntimeInputs(repository, report);
        string fixture = CompositionEvidence.ReadString(report, "repositoryFixture");
        string head = CompositionEvidence.ReadString(CompositionEvidence.Load(repository, fixture), "head");
        if (head.Length != 40 || !head.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("Missing representative checkout revision.");
        }

        foreach (JsonObject review in report["reviews"]!.AsArray().Cast<JsonObject>())
        {
            string view = CompositionEvidence.ReadString(review, "view");
            _issues.Add(view, Validate(repository, head, review));
            _layout.Add(view, Findings(review, "layout"));
            foreach (string source in ReviewedDrawings(review))
            {
                _drawings.Add((view, source));
            }
        }
    }

    internal static bool Required(string markup, bool customDrawing)
    {
        if (customDrawing)
        {
            return true;
        }

        string? element = XDocument.Parse(markup).Root?.Name.LocalName;
        return element is "Window" or "GitExtensionsForm" or "GitExtensionsFormBase" or "GitModuleForm";
    }

    internal bool Contains(string view) => _issues.ContainsKey(view);

    internal bool ShowsDrawing(string view, string source) => _drawings.Contains((view, source));

    // A drawing may appear only after opening another surface, such as the taskbar toolbar.
    // Validate these captures independently of the main window and keep findings on their own axis.
    private static IEnumerable<JsonObject> Surfaces(JsonObject review)
    {
        yield return review;
        if (review["drawingReviews"] is JsonArray drawings)
        {
            foreach (JsonObject surface in drawings.Cast<JsonObject>())
            {
                yield return surface;
            }
        }
    }

    // A consumer can instantiate a renderer without displaying its content. Both captures
    // must identify the same source explicitly, and Validate still checks each pair.
    internal static IEnumerable<string> ReviewedDrawings(JsonObject review)
        => Surfaces(review).SelectMany(DrawingsInBothPairs);

    private static IEnumerable<string> DrawingsInBothPairs(JsonObject review)
    {
        if (review["pairs"] is not JsonArray { Count: 2 } pairs)
        {
            return [];
        }

        return CompositionEvidence.ReadStrings(pairs[0]!.AsObject(), "drawings")
            .Intersect(CompositionEvidence.ReadStrings(pairs[1]!.AsObject(), "drawings"), StringComparer.Ordinal);
    }

    internal string[] LayoutFindings(string view) => _layout.GetValueOrDefault(view) ?? [];

    internal static string[] Findings(JsonObject review, string kind)
    {
        List<string> findings = [];
        foreach (JsonObject cell in Surfaces(review).SelectMany(surface => surface["pairs"]!.AsArray().Cast<JsonObject>()))
        {
            string[] kinds = CompositionEvidence.ReadStrings(cell, "findings");
            if (kinds.Any(value => value is not ("color" or "layout")))
            {
                throw new InvalidDataException("Unknown native finding. Specify color or layout.");
            }

            // Older reviews did not distinguish findings. Require classification before granting new credit.
            if (kinds.Contains(kind, StringComparer.Ordinal)
                || (kinds.Length == 0 && CompositionEvidence.ReadString(cell, "result") != "passed"))
            {
                findings.Add($"{cell["theme"]} {cell["scale"]}%: {cell["observation"]}");
            }
        }

        return [.. findings];
    }

    internal static string[] Validate(string repository, string head, JsonObject review)
    {
        HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);
        List<string> issues = [.. Findings(review, "color")];
        foreach (JsonObject surface in Surfaces(review))
        {
            ValidateSurface(repository, head, surface, files, issues);
        }

        return [.. issues];
    }

    private static void ValidateSurface(string repository, string head, JsonObject review, HashSet<string> files, List<string> issues)
    {
        HashSet<(string Theme, int Scale)> required = [("light", 100), ("dark", 150)];
        foreach (JsonObject cell in review["pairs"]!.AsArray().Cast<JsonObject>())
        {
            string theme = CompositionEvidence.ReadString(cell, "theme");
            int scale = cell["scale"]!.GetValue<int>();
            string description = CompositionEvidence.ReadString(cell, "observation");
            if (!required.Remove((theme, scale)))
            {
                issues.Add($"Unexpected or duplicate {theme} {scale}% pair.");
            }

            if (string.IsNullOrWhiteSpace(description))
            {
                issues.Add($"Review did not pass for {theme} {scale}%: {description}");
            }

            foreach (string side in new[] { "winforms", "avalonia" })
            {
                JsonObject image = cell[side]!.AsObject();
                string file = CompositionEvidence.ReadString(image, "path");
                if (CompositionEvidence.ReadString(cell, "acquisition") != "nativeMonitor"
                    || CompositionEvidence.ReadString(image, "repositoryHead") != head
                    || !files.Add(CompositionEvidence.Resolve(repository, file))
                    || !CompositionEvidence.MatchesHash(repository, image)
                    || !MatchesCapture(repository, file, head, side, theme, scale))
                {
                    issues.Add($"Invalid {side} capture for {theme} {scale}%.");
                }
            }
        }

        foreach ((string theme, int scale) in required)
        {
            issues.Add($"Missing {theme} {scale}% pair.");
        }
    }

    private static bool MatchesCapture(string repository, string path, string head, string side, string theme, int scale)
    {
        string file = CompositionEvidence.Resolve(repository, path);
        string folder = Path.GetDirectoryName(file)!;
        string dimensions = Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + "-dimensions.json");
        string fixture = Path.Combine(folder, "fixture.json");
        if (!File.Exists(dimensions) || !File.Exists(fixture))
        {
            return false;
        }

        JsonObject window = CompositionEvidence.Load(repository, dimensions);
        JsonObject checkout = CompositionEvidence.Load(repository, fixture);
        int dpi = scale * 96 / 100;
        Span<byte> header = stackalloc byte[24];
        using FileStream input = File.OpenRead(file);
        if (input.Length < header.Length)
        {
            return false;
        }

        input.ReadExactly(header);

        // The native driver writes PNGs and records the window bounds and GetDpiForWindow separately.
        return BinaryPrimitives.ReadUInt64BigEndian(header) == 0x89504E470D0A1A0A
            && header[12..16].SequenceEqual("IHDR"u8)
            && window["width"]?.GetValue<int>() == BinaryPrimitives.ReadInt32BigEndian(header[16..])
            && window["height"]?.GetValue<int>() == BinaryPrimitives.ReadInt32BigEndian(header[20..])
            && window["dpi"]?.GetValue<int>() == dpi
            && window["provenance"]?.GetValue<string>() == "GetDpiForWindow"
            && checkout["app"]?.GetValue<string>() == (side == "winforms" ? "WinForms" : "Avalonia")
            && checkout["head"]?.GetValue<string>() == head
            && checkout["theme"]?.GetValue<string>() == theme
            && checkout["dpi"]?.GetValue<int>() == dpi;
    }

    internal string[] Check(string view) =>
        _issues.TryGetValue(view, out string[]? problems) ? problems : [$"Missing native review of {view}."];
}
