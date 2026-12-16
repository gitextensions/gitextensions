using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Accept measurements only from the successful per-view tests in both legs of one gate.
internal sealed class CompositionViewEvidence
{
    private const string ThemeTest = "Theme_audit_should_measure_each_view_in_three_themes";
    private const string StateTest = "State_audit_should_measure_the_realized_controls_in_each_view";
    private static readonly string[] _platforms = ["windows", "linux"];
    private static readonly string[] _palettes = ["light", "dark", "custom"];

    private readonly Dictionary<(string Platform, string Type), HashSet<string>> _consumers = [];

    private readonly Dictionary<(string Platform, string Path, string Kind), string[]> _measurements = [];

    internal CompositionViewEvidence(string repository, string receiptPath)
    {
        JsonObject receipt = CompositionEvidence.Load(repository, receiptPath);
        if (CompositionEvidence.ReadString(receipt, "level") is not ("Batch" or "Exit")
            || CompositionEvidence.ReadString(receipt, "status") != "passed"
            || receipt["partial"]?.GetValue<bool>() != false)
        {
            throw new InvalidDataException("The view audits require a passing, complete Batch or Exit.");
        }

        CompositionEvidence.CheckRuntimeInputs(repository, receipt);
        string directory = Path.GetDirectoryName(receiptPath)!.Replace('\\', '/');
        Evidence = [receiptPath, $"{directory}/focused.trx", $"{directory}/linux-focused.trx"];
        ReadLeg("windows", "focused", Evidence[1]);
        ReadLeg("linux", "linux", Evidence[2]);
        return;

        void ReadLeg(string platform, string name, string path)
        {
            JsonObject leg = receipt["legs"]!.AsArray().Cast<JsonObject>().Single(row => CompositionEvidence.ReadString(row, "name") == name);
            XDocument trx = XDocument.Load(CompositionEvidence.Resolve(repository, path));
            XNamespace ns = trx.Root!.Name.Namespace;
            XElement[] results = [.. trx.Root.Element(ns + "Results")!.Elements(ns + "UnitTestResult")];
            if (CompositionEvidence.ReadString(leg, "status") != "passed" || leg["reusedFrom"] is not null
                || leg["failed"]?.GetValue<int>() != 0 || results.Any(test => test.Attribute("outcome")?.Value == "Failed")
                || leg["passed"]?.GetValue<int>() != results.Count(test => test.Attribute("outcome")?.Value == "Passed"))
            {
                throw new InvalidDataException($"Test results do not match the passing {name} leg.");
            }

            ReadAudit(ThemeTest, "theme-audit ");
            ReadAudit(StateTest, "state-audit ");
            return;

            void ReadAudit(string method, string prefix)
            {
                XElement? result = results.SingleOrDefault(test => test.Attribute("testName")?.Value == method);
                if (result?.Attribute("outcome")?.Value != "Passed")
                {
                    throw new InvalidDataException($"Missing passing {platform} result for {method}.");
                }

                string output = result.Element(ns + "Output")?.Element(ns + "StdOut")?.Value ?? string.Empty;
                string[] lines = [.. output.Split('\n').Where(line => line.StartsWith(prefix, StringComparison.Ordinal))];
                if (lines.Length == 0)
                {
                    throw new InvalidDataException($"No {platform} measurements from {method}.");
                }

                foreach (string line in lines)
                {
                    JsonObject row = JsonNode.Parse(line[prefix.Length..])!.AsObject();
                    string view = CompositionEvidence.ReadString(row, "Path");
                    string kind = method == StateTest ? "state" : CompositionEvidence.ReadString(row, "Theme");
                    if (method == ThemeTest && !_palettes.Contains(kind, StringComparer.Ordinal))
                    {
                        throw new InvalidDataException($"Unknown palette {kind}.");
                    }

                    string[] issues = Issues(row, kind == "state");
                    if (kind == "state" && issues.Length == 0)
                    {
                        // Only a successfully rendered and fully exercised scope can witness a code-built
                        // view, its actual base types or the bindings which produced its controls.
                        IEnumerable<string> checkedTypes = CompositionEvidence.ReadStrings(row, "Checks")
                            .Select(check => check.Split(' ', 3)[1].Split('#')[0]);
                        foreach (string type in checkedTypes.Concat(CompositionEvidence.ReadStrings(row, "Owners")))
                        {
                            if (!_consumers.TryGetValue((platform, type), out HashSet<string>? consumers))
                            {
                                consumers = new(StringComparer.Ordinal);
                                _consumers.Add((platform, type), consumers);
                            }

                            consumers.Add(view);
                        }
                    }

                    if (!_measurements.TryAdd((platform, view, kind), issues))
                    {
                        throw new InvalidDataException($"Duplicate {platform} {kind} result for {view}.");
                    }
                }
            }
        }
    }

    internal string[] Evidence { get; }

    internal string[] Consumers(string type)
    {
        if (!_consumers.TryGetValue(("windows", type), out HashSet<string>? windows)
            || !_consumers.TryGetValue(("linux", type), out HashSet<string>? linux))
        {
            return [];
        }

        return [.. windows.Intersect(linux, StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    internal string[] Check(IEnumerable<string> paths, bool state)
    {
        SortedSet<string> issues = new(StringComparer.Ordinal);
        string[] views = [.. paths];
        if (views.Length == 0)
        {
            issues.Add("No mapped view to measure.");
        }

        string[] kinds = state ? ["state"] : _palettes;
        foreach (string platform in _platforms)
        {
            foreach (string path in views)
            {
                foreach (string kind in kinds)
                {
                    string[] failures = _measurements.GetValueOrDefault((platform, path, kind)) ?? ["no measurement"];
                    foreach (string failure in failures)
                    {
                        issues.Add($"{path} {platform} {kind}: {failure}");
                    }
                }
            }
        }

        return [.. issues];
    }

    internal static string[] Issues(JsonObject row, bool state)
    {
        if (row["Issues"] is not JsonArray)
        {
            return ["missing measurement details"];
        }

        string[] issues = CompositionEvidence.ReadStrings(row, "Issues");
        if (issues.Length != 0)
        {
            return issues;
        }

        if (row["Passed"]?.GetValue<bool>() != true || row["Frame"]?.GetValue<string>() != "passed"
            || row["Checked"]?.GetValue<int>() is not > 0)
        {
            return ["failed or empty measurement"];
        }

        if (state)
        {
            int count = row["Controls"]?.GetValue<int>() ?? 0;
            if (count <= 0 || row["Checks"] is not JsonArray checks || row["Checked"]!.GetValue<int>() != checks.Count)
            {
                return ["missing control state checks"];
            }

            // Each record starts with the control ordinal and ends with a shared brush key and its actual color.
            HashSet<int> measured = [];
            foreach (JsonNode? check in checks)
            {
                string[] fields = (check?.GetValue<string>() ?? string.Empty).Split(' ');
                if (fields.Length < 5 || !int.TryParse(fields[0], out int ordinal) || ordinal < 1 || ordinal > count
                    || !fields[^2].StartsWith("GitExtensions", StringComparison.Ordinal)
                    || !fields[^2].EndsWith("Brush", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(fields[^1]))
                {
                    return ["invalid control state measurement"];
                }

                measured.Add(ordinal);
            }

            if (measured.Count != count)
            {
                return ["unmeasured controls"];
            }
        }

        return [];
    }
}
