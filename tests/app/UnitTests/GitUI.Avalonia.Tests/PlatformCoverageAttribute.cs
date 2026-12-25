using System.Reflection;
using System.Text.Json;
using System.Xml;
using GitExtensionsTests;
using NUnit.Framework.Interfaces;

[assembly: PlatformCoverage]

namespace GitExtensionsTests;

// parity-scaffolding: attribute Coverlet counter increments to individual NUnit cases before TRX validation.
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class PlatformCoverageAttribute : Attribute, ITestAction
{
    private static readonly string? Prefix = Environment.GetEnvironmentVariable("GE_PLATFORM_COVERAGE");
    private readonly List<Counters> _modules = [];
    private readonly HashSet<Assembly> _inspected = [];
    private string? _identifier;
    private string? _running;

    public ActionTargets Targets => ActionTargets.Test;

    public void BeforeTest(ITest test)
    {
        if (Prefix is null)
        {
            return;
        }

        // Coverage hosts run with no parallel workers. Avalonia may skip AfterTest when a test
        // throws or is ignored. Restart the snapshot instead of attributing its hits to the next case.
        _running = test.Id;

        FindTrackers(Prefix);
        foreach (Counters module in _modules)
        {
            module.Hits.CopyTo(module.Before, 0);
        }
    }

    public void AfterTest(ITest test)
    {
        if (Prefix is null)
        {
            return;
        }

        if (_running != test.Id)
        {
            throw new InvalidOperationException("Counter attribution requires sequential NUnit cases per test host.");
        }

        try
        {
            FindTrackers(Prefix);
            Dictionary<string, HashSet<int>> hits = new(StringComparer.Ordinal);
            // Isolated load contexts can load the same instrumented module more than once.
            // Compare each instance to its own snapshot before combining hits for this case.
            foreach (Counters module in _modules)
            {
                HashSet<int>? changed = null;
                for (int index = 0; index < module.Hits.Length; index++)
                {
                    if (module.Hits[index] > module.Before[index])
                    {
                        if (changed is null && !hits.TryGetValue(module.Name, out changed))
                        {
                            changed = [];
                            hits.Add(module.Name, changed);
                        }

                        changed.Add(index);
                    }
                }
            }

            string record = JsonSerializer.Serialize(new { test.FullName, test.Name, Identifier = _identifier, Hits = hits });
            File.AppendAllText($"{Prefix}-{Environment.ProcessId}.jsonl", record + Environment.NewLine);
        }
        finally
        {
            _running = null;
        }
    }

    private void FindTrackers(string prefix)
    {
        if (_identifier is null)
        {
            using XmlReader map = XmlReader.Create(prefix + ".xml");
            map.ReadToFollowing("Identifier");
            _identifier = map.ReadElementContentAsString();
        }

        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || !_inspected.Add(assembly))
            {
                continue;
            }

            string name = assembly.GetName().Name ?? string.Empty;
            if (name is not ("GitUI.Avalonia" or "GitCommands" or "GitExtensions.Avalonia")
                && !name.StartsWith("GitExtensions.Plugins.", StringComparison.Ordinal))
            {
                continue;
            }

            // Coverlet embeds the dots of the assembly name in the type name, not its namespace.
            Type? tracker = assembly.DefinedTypes.SingleOrDefault(type => type.Name == $"{name}_{_identifier}");
            if (tracker?.GetField("HitsArray", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) is int[] hits)
            {
                _modules.Add(new Counters(name, hits, new int[hits.Length]));
            }
        }
    }

    private sealed record Counters(string Name, int[] Hits, int[] Before);
}
