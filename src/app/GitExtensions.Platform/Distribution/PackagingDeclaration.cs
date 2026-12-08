using System.Collections.Immutable;
using System.Text.Json;

namespace GitExtensions.Platform.Distribution;

/// <summary>
///  Applies a packager's <c>packaging.json</c> to a detected profile.
/// </summary>
/// <remarks>
///  <para>
///   The file is a JSON object. <c>kind</c> names a <see cref="DistributionKind"/> for the running operating system and
///   replaces the detected kind together with its defaults. The other keys override single answers:
///   <c>sandbox</c>, <c>gitSource</c>, <c>hostBridge</c>, <c>credentialChoices</c> (an array),
///   <c>defaultCredentialChoice</c>, <c>builtInCredentialStore</c>, <c>helperLaunch</c> and <c>askPass</c>.
///   Values are the enum member names. Keys and values ignore case; unknown keys are ignored.
///  </para>
///  <para>
///   Any other problem makes the whole file invalid, so a packager never gets half of a declaration.
///  </para>
/// </remarks>
internal static class PackagingDeclaration
{
    private static readonly JsonDocumentOptions _options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <exception cref="InvalidDataException">The declaration is invalid.</exception>
    /// <exception cref="JsonException">The declaration is not JSON.</exception>
    internal static DistributionProfile Apply(DistributionProfile detected, string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, _options);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The declaration is not a JSON object.");
        }

        Dictionary<string, JsonElement> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!values.TryAdd(property.Name, property.Value))
            {
                throw new InvalidDataException($"The key '{property.Name}' appears twice.");
            }
        }

        DistributionProfile profile = detected;
        if (values.TryGetValue("kind", out JsonElement kind))
        {
            DistributionKind declaredKind = ReadEnum<DistributionKind>(kind, "kind");
            if (DistributionDefaults.GetOperatingSystem(declaredKind) != detected.Os)
            {
                throw new InvalidDataException($"The kind {declaredKind} does not run on {detected.Os}.");
            }

            profile = DistributionDefaults.For(declaredKind);
        }

        profile = profile with
        {
            Sandbox = ReadOptional(values, "sandbox", profile.Sandbox),
            GitSource = ReadOptional(values, "gitSource", profile.GitSource),
            HostBridge = ReadOptional(values, "hostBridge", profile.HostBridge),
            CredentialChoices = values.TryGetValue("credentialChoices", out JsonElement choices)
                ? ReadChoices(choices)
                : profile.CredentialChoices,
            DefaultCredentialChoice = ReadOptional(values, "defaultCredentialChoice", profile.DefaultCredentialChoice),
            BuiltInCredentialStore = ReadOptional(values, "builtInCredentialStore", profile.BuiltInCredentialStore),
            HelperLaunch = ReadOptional(values, "helperLaunch", profile.HelperLaunch),
            AskPass = ReadOptional(values, "askPass", profile.AskPass),
        };

        string? inconsistency = profile.GetInconsistency();
        if (inconsistency is not null)
        {
            throw new InvalidDataException($"The declared profile is inconsistent: {inconsistency}.");
        }

        return profile;
    }

    private static T ReadOptional<T>(Dictionary<string, JsonElement> values, string key, T current)
        where T : struct, Enum
        => values.TryGetValue(key, out JsonElement value) ? ReadEnum<T>(value, key) : current;

    private static ImmutableArray<CredentialChoice> ReadChoices(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("'credentialChoices' is not an array.");
        }

        return [.. value.EnumerateArray().Select(choice => ReadEnum<CredentialChoice>(choice, "credentialChoices"))];
    }

    private static T ReadEnum<T>(JsonElement value, string key)
        where T : struct, Enum
    {
        // Enum.TryParse also accepts numbers and comma-separated lists, which are not member names.
        string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (string.IsNullOrEmpty(text) || !text.All(char.IsAsciiLetter)
            || !Enum.TryParse(text, ignoreCase: true, out T result) || !Enum.IsDefined(result))
        {
            throw new InvalidDataException($"'{key}' has the unknown value {value.GetRawText()}.");
        }

        return result;
    }
}
