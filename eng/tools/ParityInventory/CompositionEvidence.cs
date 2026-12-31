using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Admits composition credit only when the referenced review and runtime evidence still apply.
internal static class CompositionEvidence
{
    private static readonly string[] _themes = ["light", "dark", "custom"];
    private static readonly int[] _scales = [100, 125, 150];
    private static readonly string[] _runtimeInputs =
    [
        "src", "externals", "setup", "tests", "GitExtensions.Avalonia.slnx", "global.json",
        "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
        "eng/avalonia/wsl-gate.sh", "eng/avalonia/flatpak", "eng/avalonia/gate.ps1", "eng/avalonia/gate-tests.ps1",
        "eng/avalonia/Capture-SmokeWindow.ps1", "eng/Tests.props", "eng/Tests.targets",
    ];

    internal static CompositionProofs Read(string repository, string familyManifest, string? platformReceipt)
    {
        JsonObject specification = Load(repository, familyManifest);
        if (specification["schemaVersion"]?.GetValue<int>() != 1)
        {
            throw new InvalidDataException("The control-family manifest must use schema version 1.");
        }

        Dictionary<string, CompositionControl> controls = new(StringComparer.Ordinal);
        HashSet<string> verified = new(StringComparer.Ordinal);
        foreach (JsonObject family in specification["families"]!.AsArray().Cast<JsonObject>())
        {
            string name = ReadString(family, "name");
            foreach (JsonObject control in family["controls"]!.AsArray().Cast<JsonObject>())
            {
                controls.Add(ReadString(control, "type"), new CompositionControl(name, ReadStrings(control, "styleClasses")));
            }

            if (HasCompleteFamilyEvidence(repository, family))
            {
                verified.Add(name);
            }
        }

        IReadOnlyList<string> platform = platformReceipt is null ? [] : ReadPlatformEvidence(repository, platformReceipt);
        return new CompositionProofs(controls, verified, familyManifest, platform);
    }

    internal static JsonObject Load(string repository, string path) =>
        JsonNode.Parse(File.ReadAllText(Resolve(repository, path)))?.AsObject()
        ?? throw new InvalidDataException($"Could not read JSON evidence at {path}.");

    internal static string Resolve(string repository, string path)
    {
        string resolved = Path.GetFullPath(path, repository);
        string relative = Path.GetRelativePath(repository, resolved);
        if (Path.IsPathRooted(relative) || relative is ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Evidence path is outside the repository: {path}.");
        }

        return resolved;
    }

    internal static string ReadString(JsonObject source, string key)
        => source[key]?.GetValue<string>() ?? throw new InvalidDataException($"Required string {key} is missing.");

    internal static string[] ReadStrings(JsonObject source, string key)
        => [.. (source[key]?.AsArray() ?? []).Select(node => node!.GetValue<string>())];

    private static bool HasCompleteFamilyEvidence(string repository, JsonObject family)
    {
        if (family["review"] is not JsonObject review)
        {
            return false;
        }

        string[] required = ReadStrings(family, "requiredStates");
        JsonArray inputs = review["inputs"]!.AsArray();
        if (required.Length == 0 || inputs.Count == 0
            || inputs.Cast<JsonObject>().Any(input => !MatchesHash(repository, input))
            || !File.Exists(Resolve(repository, ReadString(review, "themeEvidence"))))
        {
            return false;
        }

        string head = ReadString(Load(repository, ReadString(review, "repositoryFixture")), "head");
        HashSet<(string State, string Theme, int Scale)> cells = [];
        foreach (JsonObject cell in review["cells"]!.AsArray().Cast<JsonObject>())
        {
            string state = ReadString(cell, "state");
            string theme = ReadString(cell, "theme");
            int scale = cell["scale"]!.GetValue<int>();
            JsonObject winforms = cell["winforms"]!.AsObject();
            JsonObject avalonia = cell["avalonia"]!.AsObject();
            if (ReadString(cell, "result") != "passed"
                || ReadString(cell, "acquisition") != "nativeMonitor"
                || !required.Contains(state, StringComparer.Ordinal)
                || !_themes.Contains(theme, StringComparer.Ordinal)
                || !_scales.Contains(scale)
                || ReadString(winforms, "repositoryHead") != head
                || ReadString(avalonia, "repositoryHead") != head
                || Resolve(repository, ReadString(winforms, "path"))
                    .Equals(Resolve(repository, ReadString(avalonia, "path")), StringComparison.OrdinalIgnoreCase)
                || !MatchesHash(repository, winforms)
                || !MatchesHash(repository, avalonia)
                || !cells.Add((state, theme, scale)))
            {
                return false;
            }
        }

        return cells.Count == required.Length * _themes.Length * _scales.Length;
    }

    internal static void CheckRuntimeInputs(string repository, JsonObject receipt)
    {
        string tree = ReadString(receipt, "tree");
        if (tree.Length != 40 || !tree.All(Uri.IsHexDigit)
            || RunGit(repository, ["diff", "--quiet", tree, "--", .. _runtimeInputs]).ExitCode != 0)
        {
            throw new InvalidDataException("The evidence does not cover the current runtime and test sources.");
        }

        var untracked = RunGit(repository, ["ls-files", "--others", "--exclude-standard", "--", .. _runtimeInputs]);
        if (untracked.ExitCode != 0 || !string.IsNullOrWhiteSpace(untracked.Output))
        {
            throw new InvalidDataException("The evidence cannot cover untracked runtime or test sources.");
        }
    }

    internal static bool MatchesHash(string repository, JsonObject entry)
    {
        string path = Resolve(repository, ReadString(entry, "path"));
        if (!File.Exists(path))
        {
            return false;
        }

        using FileStream input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).Equals(ReadString(entry, "sha256"), StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> ReadPlatformEvidence(string repository, string receiptPath)
    {
        JsonObject receipt = Load(repository, receiptPath);
        if (ReadString(receipt, "level") != "Exit" || ReadString(receipt, "status") != "passed" || receipt["partial"]?.GetValue<bool>() != false)
        {
            throw new InvalidDataException("Platform composition requires a passing full Exit receipt.");
        }

        CheckRuntimeInputs(repository, receipt);
        JsonArray legs = receipt["legs"]!.AsArray();
        JsonObject linux = FindPassingLeg(legs, "linux");
        if (ReadString(linux, "filter") != "Category!=VisualParityCapture"
            || linux["passed"]?.GetValue<int>() is not > 0 || linux["failed"]?.GetValue<int>() != 0)
        {
            throw new InvalidDataException("The Linux leg must record a passing whole test assembly.");
        }

        string windows = GetLegDirectory("windows-smoke");
        string runtime = GetLegDirectory("linux-runtime");
        string flatpak = GetLegDirectory("flatpak");
        string windowsManifest = $"{windows}/windows-smoke/smoke.json";
        string waylandManifest = $"{runtime}/linux-runtime/wayland/smoke.json";
        string x11Manifest = $"{runtime}/linux-runtime/x11/smoke.json";
        string flatpakManifest = $"{flatpak}/flatpak-smoke/flatpak/smoke.json";
        if (ReadString(Load(repository, windowsManifest), "platform") != "windows"
            || ReadString(Load(repository, waylandManifest), "backend") != "wayland"
            || ReadString(Load(repository, x11Manifest), "backend") != "x11"
            || ReadString(Load(repository, flatpakManifest), "backend") != "wayland"
            || Load(repository, flatpakManifest)["confined"]?.GetValue<bool>() != true
            || ReadString(Load(repository, flatpakManifest), "x11Fallback") != "passed")
        {
            throw new InvalidDataException("The desktop smoke manifests do not identify the required runtimes.");
        }

        return [receiptPath, windowsManifest, x11Manifest, waylandManifest, flatpakManifest];

        string GetLegDirectory(string name)
        {
            JsonObject leg = FindPassingLeg(legs, name);
            string directory = Path.GetDirectoryName(receiptPath)!.Replace(Path.DirectorySeparatorChar, '/');
            if (leg["reusedFrom"] is null)
            {
                return directory;
            }

            string run = leg["reusedFrom"]!.GetValue<string>();
            if (Path.GetFileName(run) != run || run is "" or "." or "..")
            {
                throw new InvalidDataException($"The {name} leg refers to an invalid receipt directory.");
            }

            return $"{Path.GetDirectoryName(directory)!.Replace(Path.DirectorySeparatorChar, '/')}/{run}";
        }
    }

    private static JsonObject FindPassingLeg(JsonArray legs, string name)
        => legs.Cast<JsonObject>().SingleOrDefault(leg => ReadString(leg, "name") == name && ReadString(leg, "status") == "passed")
        ?? throw new InvalidDataException($"The Exit receipt has no passing {name} leg.");

    private static (int ExitCode, string Output) RunGit(string repository, string[] arguments)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = repository,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start git.");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}

// parity-scaffolding: Carries the parity composition assessment.
internal sealed record CompositionProofs(
    IReadOnlyDictionary<string, CompositionControl> Controls,
    IReadOnlySet<string> VerifiedFamilies,
    string FamilyManifest,
    IReadOnlyList<string> PlatformEvidence);
