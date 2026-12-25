using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Preserve reviewed runtime color flows that span callers, controls and resource providers.
internal static class ReviewedPaint
{
    internal static string Digest(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));

    internal static ThemeInspection Apply(ThemeInspection inspection, IReadOnlyDictionary<string, string> files,
        JsonObject reviews, Func<string, string?> readSource)
    {
        List<string> issues = [.. inspection.Issues];
        List<string> traces = [.. inspection.OriginalLiterals];
        foreach ((string path, string text) in files)
        {
            if (reviews[path] is not JsonObject review || review["sha256"]?.GetValue<string>() != Digest(text)
                || review["reason"]?.GetValue<string>() is not { Length: > 0 } reason
                || review["sources"] is not JsonObject { Count: > 0 } sources
                || sources.Any(pair => readSource(pair.Key) is not string source || Digest(source) != pair.Value?.GetValue<string>()))
            {
                continue;
            }

            HashSet<string> reviewed = CompositionEvidence.ReadStrings(review, "expressions")
                .Select(expression => $"{path}:{expression}".ReplaceLineEndings("\n"))
                .ToHashSet(StringComparer.Ordinal);
            foreach (string issue in inspection.Issues)
            {
                string normalized = issue.ReplaceLineEndings("\n");
                if (normalized.StartsWith(path + ":", StringComparison.Ordinal)
                    && normalized.Contains(" untraced paint ", StringComparison.Ordinal) && reviewed.Contains(normalized))
                {
                    issues.Remove(issue);
                    traces.Add($"{normalized} traced to {string.Join(", ", sources.Select(pair => pair.Key))}. {reason}");
                }
            }
        }

        return inspection with { Issues = [.. issues], OriginalLiterals = [.. traces] };
    }
}
