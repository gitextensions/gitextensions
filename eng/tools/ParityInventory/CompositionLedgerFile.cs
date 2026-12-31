using System.Text.Json;
using System.Text.Json.Nodes;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Preserves the existing ledger outside the values changed by composition.
internal static class CompositionLedgerFile
{
    internal static string Update(string text, JsonArray components, IReadOnlyList<string> compositionAxes, JsonSerializerOptions options)
    {
        using JsonDocument original = JsonDocument.Parse(text);
        JsonElement[] originalComponents = [.. original.RootElement.GetProperty("components").EnumerateArray()];
        if (originalComponents.Length != components.Count)
        {
            throw new InvalidDataException("Composition cannot add or remove ledger components.");
        }

        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        List<(int Start, int Length, string Value)> edits = [];
        int precedingComponentEnd = 0;
        for (int index = 0; index < originalComponents.Length; index++)
        {
            JsonElement oldComponent = originalComponents[index];
            JsonObject newComponent = components[index]!.AsObject();
            if (oldComponent.GetProperty("source").GetString() != newComponent["source"]!.GetValue<string>())
            {
                throw new InvalidDataException("Composition cannot replace or reorder ledger components.");
            }

            JsonElement oldAxes = oldComponent.GetProperty("axes");
            JsonObject newAxes = newComponent["axes"]!.AsObject();
            List<(string Key, JsonElement Before, JsonNode? After)> changes = [];
            RecordChange("complete", oldComponent.GetProperty("complete"), newComponent["complete"]);
            foreach (string axis in compositionAxes)
            {
                RecordChange(axis, oldAxes.GetProperty(axis), newAxes[axis]);
            }

            if (changes.Count == 0)
            {
                continue;
            }

            string rawComponent = oldComponent.GetRawText();
            int componentStart = text.IndexOf(rawComponent, precedingComponentEnd, StringComparison.Ordinal);
            if (componentStart < 0)
            {
                throw new InvalidDataException("The original ledger component could not be located.");
            }

            precedingComponentEnd = componentStart + rawComponent.Length;
            foreach ((string key, JsonElement before, JsonNode? after) in changes)
            {
                string quotedKey = JsonSerializer.Serialize(key);
                string rawValue = before.GetRawText();
                int keyStart = rawComponent.IndexOf(quotedKey, StringComparison.Ordinal);
                int valueStart = keyStart < 0 ? -1 : rawComponent.IndexOf(rawValue, keyStart + quotedKey.Length, StringComparison.Ordinal);
                if (keyStart < 0 || valueStart < 0 || rawComponent.AsSpan(keyStart, valueStart - keyStart).Contains('\n'))
                {
                    throw new InvalidDataException($"The original ledger value for {key} could not be located.");
                }

                int lineStart = rawComponent.LastIndexOf('\n', keyStart) + 1;
                int indent = 0;
                while (lineStart + indent < keyStart && rawComponent[lineStart + indent] == ' ')
                {
                    indent++;
                }

                string serialized = JsonSerializer.Serialize(after, options).Replace(options.NewLine, newLine + new string(' ', indent), StringComparison.Ordinal);
                edits.Add((componentStart + valueStart, rawValue.Length, serialized));
            }

            void RecordChange(string key, JsonElement before, JsonNode? after)
            {
                if (!JsonNode.DeepEquals(JsonNode.Parse(before.GetRawText()), after))
                {
                    changes.Add((key, before, after));
                }
            }
        }

        if (edits.Count == 0)
        {
            return text;
        }

        var output = new System.Text.StringBuilder(text.Length);
        int offset = 0;
        foreach ((int start, int length, string value) in edits.OrderBy(edit => edit.Start))
        {
            output.Append(text, offset, start - offset);
            output.Append(value);
            offset = start + length;
        }

        output.Append(text, offset, text.Length - offset);
        return output.ToString();
    }
}
