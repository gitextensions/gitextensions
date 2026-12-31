using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Resolves reviewed native source and test links to the exact repository declarations.
internal static class NativeEquivalentEvidence
{
    private const string TwinProject = "src/app/GitUI.Avalonia/";
    private const string EntryProject = "src/app/GitExtensions.Avalonia/";
    private const string ReporterProject = "src/app/BugReporter.Avalonia/";
    private const string PluginsRoot = "src/plugins/";
    private const string TestProject = "tests/app/UnitTests/GitUI.Avalonia.Tests/";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Validate(string manifestPath, string identity, string? implementation, string? test)
    {
        string root = FindRepositoryRoot(manifestPath);
        ValidateLink(implementation, root, identity, "nativeImplementation", isTest: false);
        ValidateLink(test, root, identity, "nativeTest", isTest: true);
    }

    private static string FindRepositoryRoot(string manifestPath)
    {
        for (DirectoryInfo? directory = new(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!);
             directory is not null;
             directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, TwinProject)))
            {
                return directory.FullName;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private static void ValidateLink(string? link, string root, string identity, string propertyName, bool isTest)
    {
        string[] parts = link?.Split('#', 2) ?? [];
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[1]))
        {
            throw new InvalidDataException($"Reviewed adaptation '{identity}' requires {propertyName} in repository/path#anchor form.");
        }

        string relativePath = parts[0];
        string anchor = parts[1];
        bool inProject = isTest
            ? relativePath.StartsWith(TestProject, StringComparison.Ordinal)
            : relativePath.StartsWith(TwinProject, StringComparison.Ordinal)
                || relativePath.StartsWith(EntryProject, StringComparison.Ordinal)
                || relativePath.StartsWith(ReporterProject, StringComparison.Ordinal)
                || (relativePath.StartsWith(PluginsRoot, StringComparison.Ordinal)
                    && (relativePath.EndsWith(".axaml", StringComparison.Ordinal)
                        || relativePath.EndsWith(".axaml.cs", StringComparison.Ordinal)
                        || relativePath.EndsWith(".NonWindows.cs", StringComparison.Ordinal)));
        if (!inProject || relativePath.Contains('\\') || relativePath.Contains(':')
            || relativePath.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new InvalidDataException($"Reviewed adaptation '{identity}' has an invalid {propertyName} project path '{relativePath}'.");
        }

        FileInfo? file = ResolveFile(root, relativePath);
        if (file is null)
        {
            throw new InvalidDataException($"Reviewed adaptation '{identity}' has a missing {propertyName} file '{relativePath}'.");
        }

        int matches = Path.GetExtension(relativePath) switch
        {
            ".cs" => CountCSharpAnchors(file.FullName, anchor, isTest),
            ".axaml" when !isTest => CountMarkupAnchors(file.FullName, anchor),
            _ => 0
        };
        if (matches != 1)
        {
            throw new InvalidDataException($"Reviewed adaptation '{identity}' must resolve {propertyName} '{link}' to one {(isTest ? "test method" : "native declaration")}, found {matches}.");
        }
    }

    private static FileInfo? ResolveFile(string root, string relativePath)
    {
        FileSystemInfo? entry = new DirectoryInfo(root);
        foreach (string segment in relativePath.Split('/'))
        {
            if (entry is not DirectoryInfo directory)
            {
                return null;
            }

            entry = directory.EnumerateFileSystemInfos(segment).SingleOrDefault(candidate => candidate.Name == segment);
        }

        return entry as FileInfo;
    }

    private static int CountCSharpAnchors(string file, string anchor, bool isTest)
    {
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
        return isTest
            ? root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Count(method => method.Identifier.ValueText == anchor && method.AttributeLists.SelectMany(list => list.Attributes)
                    .Any(attribute => IsTestAttribute(attribute.Name)))
            : root.DescendantNodes().OfType<MemberDeclarationSyntax>().Count(member => member switch
            {
                TypeDeclarationSyntax type => type.Identifier.ValueText == anchor,
                MethodDeclarationSyntax method => method.Identifier.ValueText == anchor,
                PropertyDeclarationSyntax property => property.Identifier.ValueText == anchor,
                FieldDeclarationSyntax field => field.Declaration.Variables.Any(variable => variable.Identifier.ValueText == anchor),
                EventDeclarationSyntax declaration => declaration.Identifier.ValueText == anchor,
                EventFieldDeclarationSyntax field => field.Declaration.Variables.Any(variable => variable.Identifier.ValueText == anchor),
                _ => false
            });
    }

    private static bool IsTestAttribute(NameSyntax name)
    {
        string identifier = name switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => ""
        };
        return identifier is "Test" or "TestAttribute" or "TestCase" or "TestCaseAttribute" or "TestCaseSource"
            or "TestCaseSourceAttribute" or "AvaloniaTest" or "AvaloniaTestAttribute";
    }

    private static int CountMarkupAnchors(string file, string anchor) =>
        XDocument.Load(file).Descendants().Count(element => element.Attributes().Any(attribute =>
            (attribute.Name == Xaml + "Name" || attribute.Name == Xaml + "Key"
                || attribute.Name == "Name" || attribute.Name == "Selector") && attribute.Value == anchor));
}
