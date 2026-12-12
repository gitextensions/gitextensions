using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Extracts authored property values from the Designer and matching native declarations.
internal static class DesignerPropertyInventory
{
    public static Dictionary<string, HashSet<string>> ReadApplicationProperties(IEnumerable<string> files)
    {
        Dictionary<string, HashSet<string>> properties = new(StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> bases = new(StringComparer.Ordinal);
        foreach (string path in files.Where(path => path.EndsWith(".cs", StringComparison.Ordinal)))
        {
            if (path.EndsWith(".Designer.cs", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (TypeDeclarationSyntax declaration in CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot()
                         .DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                string typeName = GetTypeName(declaration);
                if (!properties.TryGetValue(typeName, out HashSet<string>? names))
                {
                    properties[typeName] = names = new(StringComparer.Ordinal);
                    bases[typeName] = new(StringComparer.Ordinal);
                }

                foreach (PropertyDeclarationSyntax property in declaration.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (!property.Modifiers.Any(SyntaxKind.StaticKeyword)
                        && property.AccessorList?.Accessors.Any(accessor => accessor.IsKind(SyntaxKind.SetAccessorDeclaration)
                            || accessor.IsKind(SyntaxKind.InitAccessorDeclaration)) == true)
                    {
                        names.Add(property.Identifier.ValueText);
                    }
                }

                if (declaration.BaseList is { Types.Count: > 0 } baseList)
                {
                    bases[typeName].Add(GetReferencedTypeName(baseList.Types[0].Type));
                }
            }
        }

        Dictionary<string, string> uniqueNames = properties.Keys.GroupBy(name => name.Split('.')[^1], StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        foreach (string typeName in properties.Keys)
        {
            HashSet<string> visited = new(StringComparer.Ordinal) { typeName };
            Inherit(typeName, properties[typeName], visited);
        }

        foreach ((string name, string fullName) in uniqueNames)
        {
            properties.TryAdd(name, properties[fullName]);
        }

        return properties;

        void Inherit(string typeName, HashSet<string> names, HashSet<string> visited)
        {
            foreach (string baseReference in bases[typeName])
            {
                string baseType = properties.ContainsKey(baseReference)
                    ? baseReference
                    : uniqueNames.GetValueOrDefault(baseReference.Split('.')[^1], baseReference);
                if (visited.Add(baseType) && properties.TryGetValue(baseType, out HashSet<string>? baseProperties))
                {
                    names.UnionWith(baseProperties);
                    Inherit(baseType, names, visited);
                }
            }
        }
    }

    public static IEnumerable<DesignerPropertyEntry> FromCode(
        TypeDeclarationSyntax declaration,
        string part,
        bool isTwin,
        IReadOnlyDictionary<string, HashSet<string>>? applicationProperties)
    {
        if (!isTwin && !part.EndsWith(".Designer.cs", StringComparison.Ordinal))
        {
            yield break;
        }

        Dictionary<string, string> fieldTypes = declaration.Members.OfType<FieldDeclarationSyntax>()
            .SelectMany(field => field.Declaration.Variables.Select(variable => (variable.Identifier.ValueText, Type: GetReferencedTypeName(field.Declaration.Type))))
            .ToDictionary(field => field.ValueText, field => field.Type, StringComparer.Ordinal);
        IEnumerable<AssignmentExpressionSyntax> assignments = declaration.Members
            .Where(member => isTwin || member is MethodDeclarationSyntax { Identifier.ValueText: "InitializeComponent" })
            .SelectMany(member => member.DescendantNodes(node => node is not TypeDeclarationSyntax))
            .OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.IsKind(SyntaxKind.SimpleAssignmentExpression));
        foreach (AssignmentExpressionSyntax assignment in assignments)
        {
            (string target, string property) = assignment.Left switch
            {
                MemberAccessExpressionSyntax access => (NormalizeTarget(access.Expression), access.Name.Identifier.ValueText),
                IdentifierNameSyntax identifier when assignment.Parent is InitializerExpressionSyntax initializer
                    && initializer.Parent?.Parent is AssignmentExpressionSyntax parent =>
                    (NormalizeTarget(parent.Left), identifier.Identifier.ValueText),
                IdentifierNameSyntax identifier when assignment.Parent is InitializerExpressionSyntax initializer
                    && initializer.Parent?.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable }
                    && fieldTypes.ContainsKey(variable.Identifier.ValueText) =>
                    (variable.Identifier.ValueText, identifier.Identifier.ValueText),
                IdentifierNameSyntax identifier when !fieldTypes.ContainsKey(identifier.Identifier.ValueText)
                    => ("this", identifier.Identifier.ValueText),
                _ => (string.Empty, string.Empty),
            };
            if (target.Length == 0 || property.Length == 0)
            {
                continue;
            }

            string? receiverType = target == "this" ? GetTypeName(declaration) : fieldTypes.GetValueOrDefault(target);
            yield return new DesignerPropertyEntry(part, target, property, assignment.Right.ToString(),
                assignment.GetLocation().GetLineSpan().StartLinePosition.Line + 1)
            {
                ApplicationProperty = receiverType is not null
                    && (applicationProperties?.GetValueOrDefault(receiverType)
                        ?? applicationProperties?.GetValueOrDefault(receiverType.Split('.')[^1]))?.Contains(property) == true,
            };
        }
    }

    public static IEnumerable<DesignerPropertyEntry> FromMarkup(XElement root, string part)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (XElement element in root.DescendantsAndSelf())
        {
            string? target = element == root ? "this" : (string?)element.Attribute(x + "Name") ?? (string?)element.Attribute("Name");
            if (target is null)
            {
                continue;
            }

            foreach (XAttribute attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration
                         && attribute.Name.NamespaceName != x.NamespaceName))
            {
                yield return new DesignerPropertyEntry(part, target, attribute.Name.LocalName, attribute.Value, ((IXmlLineInfo)attribute).LineNumber);
            }

            foreach (XElement child in element.Elements().Where(child => child.Name.LocalName.Contains('.')))
            {
                string property = child.Name.LocalName[(child.Name.LocalName.LastIndexOf('.') + 1)..];
                yield return new DesignerPropertyEntry(part, target, property, child.Value, ((IXmlLineInfo)child).LineNumber);
            }
        }
    }

    private static string NormalizeTarget(ExpressionSyntax target)
        => target.ToString().StartsWith("this.", StringComparison.Ordinal) ? target.ToString()[5..] : target.ToString();

    private static string GetReferencedTypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => $"{GetReferencedTypeName(qualified.Left)}.{qualified.Right.Identifier.ValueText}",
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static string GetTypeName(TypeDeclarationSyntax declaration)
        => string.Join(".", declaration.Ancestors()
            .Select(node => node switch
            {
                BaseNamespaceDeclarationSyntax space => space.Name.ToString(),
                TypeDeclarationSyntax type => type.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>()
            .Reverse()
            .Append(declaration.Identifier.ValueText));
}
