using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Review platform choices independently of composition and ledger credit.
internal sealed record PlatformPlacement(string Path, int Line, int Column, string Layer, string Member, string Api, string Kind, string Route, bool Conditional)
{
    private const string Desktop = "Windows and unconfined Linux";
    private const string Sandbox = "Unconfined Linux and installed Flatpak";
    private const string Display = "Wayland, X11 and failed Wayland with X11 fallback";

    internal static bool InScope(string path)
        => !path.Contains("/obj/", StringComparison.Ordinal) && !path.Contains("/bin/", StringComparison.Ordinal)
            && (path.StartsWith("src/app/GitUI.Avalonia/", StringComparison.Ordinal)
                || path.StartsWith("src/app/BugReporter.Avalonia/", StringComparison.Ordinal)
                || path.StartsWith("src/app/GitExtensions.Platform/", StringComparison.Ordinal)
                || path.StartsWith("src/app/GitExtensions.Avalonia/", StringComparison.Ordinal)
                || (path.StartsWith("src/plugins/", StringComparison.Ordinal)
                    && (path.EndsWith(".NonWindows.cs", StringComparison.Ordinal) || path.EndsWith(".axaml.cs", StringComparison.Ordinal))));

    internal static IReadOnlyList<PlatformPlacement> Inspect()
    {
        IEnumerable<string> files = Directory.EnumerateFiles("src", "*.cs", SearchOption.AllDirectories)
            .Select(path => path.Replace('\\', '/')).Where(InScope);
        IEnumerable<SyntaxTree> sources = files.Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), path: path));
        return Analyze(sources);
    }

    internal static IReadOnlyList<PlatformPlacement> Analyze(IEnumerable<SyntaxTree> sources)
    {
        SyntaxTree[] trees = sources.OrderBy(tree => tree.FilePath, StringComparer.Ordinal).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create("Placement",
            [.. trees, CSharpSyntaxTree.ParseText("global using System;")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        Dictionary<ISymbol, string> wrappers = new(SymbolEqualityComparer.Default);
        List<PlatformPlacement> rows = [];
        foreach (SyntaxTree tree in trees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (IdentifierNameSyntax id in References(tree))
            {
                if (id.Identifier.ValueText is not ("IsWindows" or "IsLinux" or "IsMacOS" or "IsFlatpak" or "IsWindowsVersionAtLeast" or "IsOSPlatform")
                    || model.GetSymbolInfo(id).Symbol is not ISymbol symbol
                    || symbol.ContainingType?.ToDisplayString() is not ("GitExtensions.Platform.AppPlatform" or "System.OperatingSystem" or "System.Runtime.InteropServices.RuntimeInformation"))
                {
                    continue;
                }

                string route = symbol.Name switch
                {
                    "IsFlatpak" => Sandbox,
                    "IsMacOS" => "Release build",
                    _ => Desktop
                };
                Add(id, symbol, "guard", route);

                // Follow predicates even when a view imports the wrapper through an alias.
                ISymbol? predicate = model.GetEnclosingSymbol(id.SpanStart);
                if (predicate is IMethodSymbol { AssociatedSymbol: { } property })
                {
                    predicate = property;
                }

                if (predicate is IPropertySymbol { Type.SpecialType: SpecialType.System_Boolean }
                    or IMethodSymbol { ReturnType.SpecialType: SpecialType.System_Boolean })
                {
                    if (!wrappers.ContainsKey(predicate) || route == Sandbox)
                    {
                        wrappers[predicate] = route;
                    }
                }
            }
        }

        HashSet<string> names = wrappers.Keys.Select(symbol => symbol.Name).ToHashSet(StringComparer.Ordinal);
        names.UnionWith(["HostEnabled", "ForwardConsoleCommand", "Attach", "InitializeEnvironment", "User",
            "Run", "GitCommand", "Owns", "Selected", "SupportsProgrammaticPositioning", "CanRegisterInstallation", "ShowScript"]);
        foreach (SyntaxTree tree in trees)
        {
            SemanticModel model = compilation.GetSemanticModel(tree);
            foreach (IdentifierNameSyntax id in References(tree).Where(id => names.Contains(id.Identifier.ValueText)))
            {
                // An AXAML field or third-party argument type can be missing in this source-only compilation.
                SymbolInfo info = model.GetSymbolInfo(id);
                ISymbol? symbol = info.Symbol ?? (info.CandidateSymbols is [var only] ? only : null);
                if (symbol?.ContainingType is null)
                {
                    continue;
                }

                // A service consumer needs route evidence without being a misplaced OS guard.
                string? route = (symbol.ContainingType.ToDisplayString(), symbol.Name) switch
                {
                    ("GitExtensions.Platform.Terminal.FlatpakShellSettings", "HostEnabled" or "ForwardConsoleCommand")
                    or ("GitExtensions.Platform.Terminal.ScriptLaunch", "User")
                    or ("GitExtensions.Platform.Terminal.BatchScript", "Run" or "GitCommand")
                    or ("GitExtensions.Platform.Host.BuiltInEditor", "Owns")
                    or ("GitUI.HelperDialogs.FormProcess", "ShowScript")
                    or ("GitUI.Compat.CredentialOptions", "Attach")
                    or ("GitUI.Compat.FlatpakHostGit", "InitializeEnvironment") => Sandbox,
                    ("GitExtensions.Platform.Git.GitInstallation", "CanRegisterInstallation") => Desktop,
                    ("GitExtensions.Platform.Desktop.LinuxDesktopBackend", "Selected" or "SupportsProgrammaticPositioning") => Display,
                    _ => wrappers.GetValueOrDefault(symbol)
                };
                if (route is not null && symbol.ContainingType.ToDisplayString() != "GitExtensions.Platform.AppPlatform")
                {
                    Add(id, symbol, "consumer", route);
                }
            }
        }

        return rows.OrderBy(row => row.Path, StringComparer.Ordinal).ThenBy(row => row.Line).ThenBy(row => row.Column).ToArray();

        void Add(IdentifierNameSyntax id, ISymbol symbol, string kind, string route)
        {
            PlatformSite site = PlatformSite.From(id);
            string path = site.Path.Replace('\\', '/');
            string layer = path switch
            {
                _ when path.Contains("/GitExtensions.Platform/", StringComparison.Ordinal) => "platform",
                _ when path.Contains("/GitUI.Avalonia/Compat/", StringComparison.Ordinal) => "UI compat",
                _ when path.Contains("/GitExtensions.Avalonia/", StringComparison.Ordinal) => "application",
                _ when path.Contains("/plugins/", StringComparison.Ordinal) => "plugin",
                _ => "UI"
            };
            string member = compilation.GetSemanticModel(id.SyntaxTree).GetEnclosingSymbol(id.SpanStart)?.Name ?? string.Empty;
            rows.Add(new(path, site.Line, site.Column, layer, member, $"{symbol.ContainingType.Name}.{symbol.Name}", kind, route, site.Conditional));
        }

        static IEnumerable<IdentifierNameSyntax> References(SyntaxTree tree)
            => tree.GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(id => !id.Ancestors().Any(parent => parent is UsingDirectiveSyntax or AttributeSyntax));
    }
}
