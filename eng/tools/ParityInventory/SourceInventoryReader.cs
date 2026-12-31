using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Extracts comparable functional facts from C# partials and Avalonia markup.
internal static class SourceInventoryReader
{
    public static SourceInventory Read(
        string root,
        string typeName,
        IReadOnlySet<string> englishKeys,
        bool isTwin)
    {
        string fullRoot = Path.GetFullPath(root);
        string className = typeName[(typeName.LastIndexOf('.') + 1)..];
        string[] codeFiles = Directory.GetFiles(fullRoot, "*.cs", SearchOption.AllDirectories);
        IReadOnlyDictionary<string, HashSet<string>>? applicationProperties = isTwin
            ? null
            : DesignerPropertyInventory.ReadApplicationProperties(codeFiles);
        List<MutablePart> parts = [];
        foreach (string file in codeFiles.OrderBy(path => path, StringComparer.Ordinal))
        {
            ReadCSharp(fullRoot, file, typeName, className, isTwin, parts, applicationProperties);
        }

        if (isTwin)
        {
            foreach (string file in Directory.EnumerateFiles(fullRoot, "*.axaml", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.Ordinal))
            {
                ReadAxaml(fullRoot, file, typeName, englishKeys, parts);
            }
        }

        if (parts.Count == 0)
        {
            throw new InvalidDataException($"Type '{typeName}' was not found below '{fullRoot}'.");
        }

        return CreateInventory(root, className, englishKeys, isTwin, parts);
    }

    public static SourceInventory ReadFiles(
        string root,
        string typeName,
        IReadOnlySet<string> englishKeys,
        bool isTwin,
        IEnumerable<string> files,
        IReadOnlyDictionary<string, string>? mappedDesigners = null,
        IReadOnlyDictionary<string, HashSet<string>>? applicationProperties = null)
    {
        string fullRoot = Path.GetFullPath(root);
        string className = typeName[(typeName.LastIndexOf('.') + 1)..];
        List<MutablePart> parts = [];
        foreach (string file in files.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            if (file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                if (isTwin)
                {
                    ReadAxaml(fullRoot, file, typeName, englishKeys, parts, mappedDesigners?.GetValueOrDefault(file));
                }
            }
            else if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                ReadCSharp(fullRoot, file, typeName, className, isTwin, parts, applicationProperties);
            }
        }

        if (parts.Count == 0)
        {
            throw new InvalidDataException($"Type '{typeName}' was not found in the supplied files.");
        }

        return CreateInventory(root, className, englishKeys, isTwin, parts);
    }

    public static IReadOnlyList<string> DiscoverTopLevelTypeNames(string file)
    {
        if (!File.Exists(file))
        {
            return [];
        }

        if (file.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
        {
            XDocument document = XDocument.Load(file);
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            string? className = (string?)document.Root?.Attribute(x + "Class");
            return string.IsNullOrWhiteSpace(className) ? [] : [className];
        }

        if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            File.ReadAllText(file),
            new CSharpParseOptions(LanguageVersion.Preview));
        return tree.GetCompilationUnitRoot().DescendantNodes()
            .OfType<TypeDeclarationSyntax>()
            .Where(IsSupportedTypeDeclaration)
            .Where(declaration => !declaration.Ancestors().OfType<TypeDeclarationSyntax>().Any())
            .Select(GetTypeName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
    }

    public static string? DiscoverTranslationCategory(
        string root,
        string typeName,
        IEnumerable<string>? files = null)
    {
        string fullRoot = Path.GetFullPath(root);
        IEnumerable<string> sourceFiles = files ?? Directory.EnumerateFiles(
            fullRoot,
            "*.cs",
            SearchOption.AllDirectories);
        string className = typeName[(typeName.LastIndexOf('.') + 1)..];
        string? designerCategory = null;
        foreach (string file in sourceFiles.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(
                File.ReadAllText(file),
                new CSharpParseOptions(LanguageVersion.Preview));
            TypeDeclarationSyntax? declaration = tree.GetCompilationUnitRoot().DescendantNodes()
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(candidate =>
                    IsSupportedTypeDeclaration(candidate)
                    && string.Equals(candidate.Identifier.ValueText, className, StringComparison.Ordinal)
                    && string.Equals(GetTypeName(candidate), typeName, StringComparison.Ordinal));
            PropertyDeclarationSyntax? property = declaration?.Members
                .OfType<PropertyDeclarationSyntax>()
                .FirstOrDefault(candidate => candidate.Identifier.ValueText == "TranslationCategoryName");
            ExpressionSyntax? expression = property?.ExpressionBody?.Expression
                ?? property?.AccessorList?.Accessors
                    .FirstOrDefault(accessor => accessor.Keyword.IsKind(SyntaxKind.GetKeyword))
                    ?.ExpressionBody?.Expression;
            if (expression is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.StringLiteralExpression))
            {
                return literal.Token.ValueText;
            }

            if (Path.GetFileName(file) == $"{className}.Designer.cs")
            {
                designerCategory = declaration?.Members.OfType<MethodDeclarationSyntax>()
                    .FirstOrDefault(method => method.Identifier.ValueText == "InitializeComponent")?.Body?.Statements
                    .OfType<ExpressionStatementSyntax>()
                    .Select(statement => statement.Expression)
                    .OfType<AssignmentExpressionSyntax>()
                    .Where(assignment => assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "Name" }
                        or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "Name" })
                    .Select(assignment => GetStaticTranslationName(assignment.Right))
                    .FirstOrDefault(name => !string.IsNullOrEmpty(name)) ?? designerCategory;
            }
        }

        return designerCategory;
    }

    private static SourceInventory CreateInventory(
        string root,
        string className,
        IReadOnlySet<string> englishKeys,
        bool isTwin,
        List<MutablePart> parts)
    {
        bool hasDesignerPart = parts.Any(part =>
            string.Equals(
                Path.GetFileName(part.Path),
                $"{className}.Designer.cs",
                StringComparison.Ordinal));
        bool projectControlTranslations = !parts.Any(part => part.SuppressControlTranslations);
        HashSet<string> potentiallyVisibleColumns = parts.SelectMany(part => part.PotentiallyVisibleColumns).ToHashSet(StringComparer.Ordinal);
        HashSet<string> runtimeTranslatedCaptions = parts.SelectMany(part => part.RuntimeTranslatedCaptions).ToHashSet(StringComparer.Ordinal);
        List<TranslationKeyEntry> keys = parts.SelectMany(part => part.TranslationKeys.Concat(
                part.ControlTranslationKeys.Where(key => (projectControlTranslations
                    && (!part.HiddenColumnCaptionKeys.Contains(key.Key) || potentiallyVisibleColumns.Contains(key.Key))
                    && (isTwin || !runtimeTranslatedCaptions.Contains(key.Key) || !englishKeys.Contains($"_{key.Key}")))
                    || (!isTwin && englishKeys.Contains(key.Key)))))
            .GroupBy(entry => (entry.Key, entry.Origin))
            .Select(group => group.First() with { InEnglishCatalog = englishKeys.Contains(group.Key.Key) })
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ThenBy(entry => entry.Origin, StringComparer.Ordinal)
            .ToList();

        return new SourceInventory
        {
            Root = NormalizePath(root),
            Parts = parts.OrderBy(part => part.Path, StringComparer.Ordinal)
                .Select(part => new SourcePart
                {
                    Path = part.Path,
                    ExpectedTwinPath = !isTwin ? GetExpectedTwinPath(part.Path, className, hasDesignerPart) : null,
                    IsAbstractDesignerMarker = part.IsAbstractDesignerMarker
                })
                .ToArray(),
            Members = parts.SelectMany(part => part.Members)
                .OrderBy(entry => entry.Part, StringComparer.Ordinal).ThenBy(entry => entry.Order).ToArray(),
            EventWiring = parts.SelectMany(part => part.EventWiring)
                .OrderBy(entry => entry.Part, StringComparer.Ordinal)
                .ThenBy(entry => entry.Target, StringComparer.Ordinal)
                .ThenBy(entry => entry.Event, StringComparer.Ordinal)
                .ThenBy(entry => entry.Handler, StringComparer.Ordinal)
                .ToArray(),
            EventHandlers = parts.SelectMany(part => part.EventHandlers).Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            Menus = parts.SelectMany(part => part.Menus)
                .OrderBy(entry => entry.Part, StringComparer.Ordinal)
                .ThenBy(entry => entry.Parent, StringComparer.Ordinal)
                .ThenBy(entry => entry.Order)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .ToArray(),
            HotkeyCommandIds = parts.SelectMany(part => part.HotkeyCommandIds).Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            Settings = parts.SelectMany(part => part.Settings)
                .GroupBy(entry => (entry.Part, entry.Key, entry.Access))
                .Select(group => group.First())
                .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .ThenBy(entry => entry.Access, StringComparer.Ordinal)
                .ThenBy(entry => entry.Part, StringComparer.Ordinal)
                .ToArray(),
            TranslationStrings = parts.SelectMany(part => part.TranslationStrings)
                .OrderBy(entry => entry.Name, StringComparer.Ordinal)
                .ThenBy(entry => entry.Part, StringComparer.Ordinal)
                .ToArray(),
            TranslationKeys = keys,
            DesignerProperties = parts.SelectMany(part => part.DesignerProperties)
                .OrderBy(entry => entry.Part, StringComparer.Ordinal)
                .ThenBy(entry => entry.Line)
                .ToArray(),
            Comments = parts.SelectMany(part => part.Comments)
                .OrderBy(entry => entry.Part, StringComparer.Ordinal)
                .ThenBy(entry => entry.Line)
                .ThenBy(entry => entry.Anchor, StringComparer.Ordinal)
                .ThenBy(entry => entry.Placement, StringComparer.Ordinal)
                .ThenBy(entry => entry.Order)
                .ToArray()
        };
    }

    private static void ReadCSharp(
        string root,
        string file,
        string typeName,
        string className,
        bool isTwin,
        List<MutablePart> parts,
        IReadOnlyDictionary<string, HashSet<string>>? applicationProperties)
    {
        string text = File.ReadAllText(file);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Preview));
        CompilationUnitSyntax unit = tree.GetCompilationUnitRoot();
        foreach (TypeDeclarationSyntax declaration in unit.DescendantNodes().OfType<TypeDeclarationSyntax>()
                     .Where(IsSupportedTypeDeclaration))
        {
            if (!MatchesType(declaration, typeName))
            {
                continue;
            }

            string relativePath = NormalizePath(Path.GetRelativePath(root, file));
            MutablePart part = new(relativePath)
            {
                SuppressControlTranslations = SuppressesControlTranslations(declaration)
            };
            ExtractMembers(declaration, part, classifyWinFormsOnly: !isTwin);
            ExtractEventWiring(declaration, part);
            ExtractMenus(declaration, part);
            ExtractHotkeys(declaration, part);
            ExtractSettings(declaration, part);
            ExtractTranslationStrings(declaration, className, part);
            ExtractExplicitTranslationKeys(declaration, className, part);
            ExtractDesignerTranslationKeys(declaration, className, part);
            part.DesignerProperties.AddRange(DesignerPropertyInventory.FromCode(declaration, relativePath, isTwin, applicationProperties));
            ExtractComments(declaration, tree, part);
            parts.Add(part);
        }
    }

    private static bool SuppressesControlTranslations(TypeDeclarationSyntax declaration)
    {
        if (declaration.AttributeLists.SelectMany(list => list.Attributes)
            .Any(attribute => attribute.Name.ToString() is "Untranslated" or "UntranslatedAttribute"))
        {
            return true;
        }

        return declaration.BaseList is { Types.Count: > 0 } baseList
            && baseList.Types[0].Type.ToString() is "Form" or "UserControl"
                or "System.Windows.Forms.Form" or "System.Windows.Forms.UserControl"
                or "Avalonia.Controls.UserControl"
            && !baseList.Types.Skip(1).Any(type => type.Type.ToString().Split('.')[^1] == "ITranslate");
    }

    private static void ExtractComments(
        TypeDeclarationSyntax declaration,
        SyntaxTree tree,
        MutablePart part)
    {
        foreach (SyntaxTrivia trivia in declaration.DescendantTrivia(descendIntoTrivia: true)
                     .Where(IsComment)
                     .OrderBy(item => item.SpanStart))
        {
            MemberDeclarationSyntax? member = trivia.Token.Parent?.AncestorsAndSelf()
                .OfType<MemberDeclarationSyntax>()
                .FirstOrDefault(candidate =>
                    candidate != declaration
                    && candidate.AncestorsAndSelf().Contains(declaration));
            string anchor = member is null ? "$type" : GetCommentAnchor(declaration, member);
            string placement = member switch
            {
                null => "leading",
                _ when trivia.Span.End <= member.SpanStart => "leading",
                _ when trivia.SpanStart >= member.Span.End => "trailing",
                _ => "body"
            };
            int order = part.Comments.Count(comment =>
                comment.Anchor == anchor && comment.Placement == placement);
            int line = tree.GetLineSpan(trivia.Span).StartLinePosition.Line + 1;
            part.Comments.Add(new CommentEntry
            {
                Part = part.Path,
                Anchor = anchor,
                Placement = placement,
                Order = order,
                Kind = GetCommentKind(trivia),
                Line = line,
                Text = NormalizeCommentText(trivia)
            });
        }
    }

    internal static bool IsComment(SyntaxTrivia trivia) =>
        trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)
        || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)
        || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)
        || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);

    internal static string GetCommentAnchor(
        TypeDeclarationSyntax declaration,
        MemberDeclarationSyntax member)
    {
        return string.Join(
            "/",
            member.AncestorsAndSelf()
                .OfType<MemberDeclarationSyntax>()
                .TakeWhile(candidate => candidate != declaration)
                .Reverse()
                .Select(GetMemberAnchor));
    }

    internal static string GetMemberAnchor(MemberDeclarationSyntax member) =>
        member switch
        {
            FieldDeclarationSyntax field => $"field:{string.Join(",", field.Declaration.Variables.Select(variable => variable.Identifier.ValueText))}",
            EventFieldDeclarationSyntax eventField => $"event:{string.Join(",", eventField.Declaration.Variables.Select(variable => variable.Identifier.ValueText))}",
            PropertyDeclarationSyntax property => $"property:{property.Identifier.ValueText}",
            IndexerDeclarationSyntax indexer => $"indexer:this{Normalize(indexer.ParameterList)}",
            EventDeclarationSyntax eventDeclaration => $"event:{eventDeclaration.Identifier.ValueText}",
            MethodDeclarationSyntax method => $"method:{method.Identifier.ValueText}{Normalize(method.ParameterList)}",
            ConstructorDeclarationSyntax constructor => $"constructor:{constructor.Identifier.ValueText}{Normalize(constructor.ParameterList)}",
            DestructorDeclarationSyntax destructor =>
                $"destructor:{destructor.Identifier.ValueText}{Normalize(destructor.ParameterList)}",
            OperatorDeclarationSyntax operatorDeclaration =>
                $"operator:{operatorDeclaration.OperatorToken.ValueText}{Normalize(operatorDeclaration.ParameterList)}",
            ConversionOperatorDeclarationSyntax conversion =>
                $"conversion:{conversion.ImplicitOrExplicitKeyword.ValueText}:"
                + $"{Normalize(conversion.Type)}{Normalize(conversion.ParameterList)}",
            EnumDeclarationSyntax enumDeclaration => $"enum:{enumDeclaration.Identifier.ValueText}",
            ClassDeclarationSyntax nestedClass => $"class:{nestedClass.Identifier.ValueText}",
            StructDeclarationSyntax nestedStruct => $"struct:{nestedStruct.Identifier.ValueText}",
            InterfaceDeclarationSyntax nestedInterface => $"interface:{nestedInterface.Identifier.ValueText}",
            DelegateDeclarationSyntax nestedDelegate =>
                $"delegate:{nestedDelegate.Identifier.ValueText}{Normalize(nestedDelegate.ParameterList)}",
            _ => member.Kind().ToString()
        };

    private static string GetCommentKind(SyntaxTrivia trivia) =>
        trivia.Kind() switch
        {
            SyntaxKind.SingleLineCommentTrivia => "singleLine",
            SyntaxKind.MultiLineCommentTrivia => "multiLine",
            SyntaxKind.SingleLineDocumentationCommentTrivia => "xmlDoc",
            SyntaxKind.MultiLineDocumentationCommentTrivia => "xmlDoc",
            _ => throw new InvalidOperationException($"Trivia '{trivia.Kind()}' is not a comment.")
        };

    internal static string NormalizeCommentText(SyntaxTrivia trivia)
    {
        string text = trivia.ToFullString().Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.StartsWith("///", StringComparison.Ordinal))
            {
                line = line[3..];
            }
            else if (line.StartsWith("//", StringComparison.Ordinal))
            {
                line = line[2..];
            }
            else
            {
                line = line.TrimStart('/', '*').TrimEnd('/', '*');
            }

            lines[index] = line.Trim();
        }

        return Regex.Replace(
            string.Join(" ", lines.Where(line => line.Length > 0)),
            @"\s+",
            " ").Trim();
    }

    private static bool MatchesType(TypeDeclarationSyntax declaration, string typeName) =>
        string.Equals(GetTypeName(declaration), typeName, StringComparison.Ordinal);

    private static bool IsSupportedTypeDeclaration(TypeDeclarationSyntax declaration) =>
        declaration is ClassDeclarationSyntax or StructDeclarationSyntax or InterfaceDeclarationSyntax;

    internal static string GetTypeName(TypeDeclarationSyntax declaration)
    {
        string namespaceName = string.Join(
            ".",
            declaration.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()
                .Reverse()
                .Select(item => item.Name.ToString()));
        string containingNames = string.Join(".", declaration.AncestorsAndSelf()
            .OfType<TypeDeclarationSyntax>().Reverse().Select(type => type.Identifier.ValueText));
        string candidate = string.IsNullOrEmpty(namespaceName)
            ? containingNames
            : $"{namespaceName}.{containingNames}";
        return candidate;
    }

    private static void ExtractMembers(
        TypeDeclarationSyntax declaration,
        MutablePart part,
        string? containingType = null,
        bool includePrimary = true,
        bool classifyWinFormsOnly = false)
    {
        IReadOnlyList<MemberEntry> primaryMembers = includePrimary ? GetPrimaryMembers(declaration, part.Path, containingType) : [];
        part.Members.AddRange(primaryMembers);
        int order = primaryMembers.Count;
        foreach (MemberDeclarationSyntax member in declaration.Members)
        {
            string accessibility = GetAccessibility(member.Modifiers);
            bool isWinFormsOnlyCandidate = classifyWinFormsOnly && WinFormsOnlyMemberClassifier.IsCandidate(member);
            switch (member)
            {
                case FieldDeclarationSyntax field:
                    foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                    {
                        part.Members.Add(NewMember(part.Path, order++, "field", variable.Identifier.ValueText,
                            accessibility, $"{field.Declaration.Type} {variable.Identifier.ValueText}", containingType, isWinFormsOnlyCandidate));
                    }

                    break;
                case EventFieldDeclarationSyntax eventField:
                    foreach (VariableDeclaratorSyntax variable in eventField.Declaration.Variables)
                    {
                        part.Members.Add(NewMember(part.Path, order++, "event", variable.Identifier.ValueText,
                            accessibility, $"{eventField.Declaration.Type} {variable.Identifier.ValueText}", containingType));
                    }

                    break;
                case PropertyDeclarationSyntax property:
                    part.Members.Add(NewMember(part.Path, order++, "property", property.Identifier.ValueText,
                        accessibility, $"{property.Type} {property.Identifier.ValueText}", containingType));
                    break;
                case MethodDeclarationSyntax method:
                    part.Members.Add(NewMember(part.Path, order++, "method", method.Identifier.ValueText,
                        accessibility, $"{method.ReturnType} {method.ExplicitInterfaceSpecifier}{method.Identifier}{Normalize(method.TypeParameterList)}{Normalize(method.ParameterList)}", containingType, isWinFormsOnlyCandidate));
                    break;
                case IndexerDeclarationSyntax indexer:
                    part.Members.Add(NewMember(part.Path, order++, "indexer", "this",
                        accessibility, $"{indexer.Type} {indexer.ExplicitInterfaceSpecifier}this{Normalize(indexer.ParameterList)}", containingType));
                    break;
                case OperatorDeclarationSyntax operation:
                    part.Members.Add(NewMember(part.Path, order++, "operator", operation.OperatorToken.ValueText,
                        accessibility, $"{operation.ReturnType} operator {(operation.CheckedKeyword.IsKind(SyntaxKind.CheckedKeyword) ? "checked " : string.Empty)}{operation.OperatorToken}{Normalize(operation.ParameterList)}", containingType));
                    break;
                case ConversionOperatorDeclarationSyntax conversion:
                    part.Members.Add(NewMember(part.Path, order++, "conversion", conversion.ImplicitOrExplicitKeyword.ValueText,
                        accessibility, $"{conversion.ImplicitOrExplicitKeyword} operator {(conversion.CheckedKeyword.IsKind(SyntaxKind.CheckedKeyword) ? "checked " : string.Empty)}{conversion.Type}{Normalize(conversion.ParameterList)}", containingType));
                    break;
                case ConstructorDeclarationSyntax constructor:
                    part.Members.Add(NewMember(part.Path, order++, "constructor", constructor.Identifier.ValueText,
                        accessibility, $"{(constructor.Modifiers.Any(SyntaxKind.StaticKeyword) ? "static " : string.Empty)}{constructor.Identifier}{Normalize(constructor.ParameterList)}", containingType, isWinFormsOnlyCandidate));
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    part.Members.Add(NewMember(part.Path, order++, "enum", enumDeclaration.Identifier.ValueText,
                        accessibility, enumDeclaration.Identifier.ValueText, containingType));
                    break;
                case ClassDeclarationSyntax nestedClass:
                    part.Members.Add(NewMember(part.Path, order++, "class", nestedClass.Identifier.ValueText,
                        accessibility, nestedClass.Identifier.ValueText, containingType, isWinFormsOnlyCandidate));
                    break;
                case StructDeclarationSyntax nestedStruct:
                    part.Members.Add(NewMember(part.Path, order++, "struct", nestedStruct.Identifier.ValueText,
                        accessibility, nestedStruct.Identifier.ValueText, containingType, isWinFormsOnlyCandidate));
                    break;
                case InterfaceDeclarationSyntax nestedInterface:
                    part.Members.Add(NewMember(part.Path, order++, "interface", nestedInterface.Identifier.ValueText,
                        accessibility, nestedInterface.Identifier.ValueText, containingType));
                    break;
                case RecordDeclarationSyntax nestedRecord:
                    part.Members.Add(NewMember(part.Path, order++, "record", nestedRecord.Identifier.ValueText,
                        accessibility, nestedRecord.Identifier.ValueText, containingType));
                    break;
            }

            if (member is TypeDeclarationSyntax nestedType)
            {
                string nestedName = containingType is null
                    ? nestedType.Identifier.ValueText : $"{containingType}.{nestedType.Identifier.ValueText}";
                ExtractMembers(nestedType, part, nestedName, classifyWinFormsOnly: classifyWinFormsOnly);
            }
        }
    }

    internal static IReadOnlyList<MemberEntry> GetDeclaredMembers(TypeDeclarationSyntax declaration)
    {
        List<MemberEntry> members = [.. GetPrimaryMembers(declaration, "-1")];
        int primaryCount = members.Count;
        for (int index = 0; index < declaration.Members.Count; index++)
        {
            MutablePart part = new(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ExtractMembers(declaration.WithMembers(SyntaxFactory.SingletonList(declaration.Members[index])), part, includePrimary: false);
            members.AddRange(part.Members.Where(member => member.ContainingType is null)
                .Select(member => member with { Order = index + primaryCount }));
        }

        return members;
    }

    internal static IReadOnlyList<MemberEntry> GetPrimaryMembers(
        TypeDeclarationSyntax declaration,
        string part = "",
        string? containingType = null)
    {
        if (declaration.ParameterList is not ParameterListSyntax parameters)
        {
            return [];
        }

        List<MemberEntry> members =
        [
            NewMember(part, 0, "constructor", declaration.Identifier.ValueText,
                declaration.Modifiers.Any(SyntaxKind.AbstractKeyword) ? "protected" : "public",
                $"{declaration.Identifier}{Normalize(parameters)}", containingType)
        ];
        if (declaration is RecordDeclarationSyntax)
        {
            HashSet<string> explicitNames = declaration.Members.OfType<PropertyDeclarationSyntax>()
                .Select(property => property.Identifier.ValueText)
                .Concat(declaration.Members.OfType<FieldDeclarationSyntax>()
                    .SelectMany(field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText)))
                .ToHashSet(StringComparer.Ordinal);
            foreach (ParameterSyntax parameter in parameters.Parameters.Where(parameter =>
                         !explicitNames.Contains(parameter.Identifier.ValueText)))
            {
                members.Add(NewMember(part, members.Count, "property", parameter.Identifier.ValueText,
                    "public", $"{parameter.Type} {parameter.Identifier.ValueText}", containingType));
            }
        }

        return members;
    }

    private static MemberEntry NewMember(
        string part,
        int order,
        string kind,
        string name,
        string accessibility,
        string signature,
        string? containingType = null,
        bool isWinFormsOnlyCandidate = false) =>
        new()
        {
            Part = part,
            ContainingType = containingType,
            Order = order,
            Kind = kind,
            Name = name,
            Accessibility = accessibility,
            Signature = Normalize(signature),
            IsWinFormsOnlyCandidate = isWinFormsOnlyCandidate
        };

    private static void ExtractEventWiring(TypeDeclarationSyntax declaration, MutablePart part)
    {
        HashSet<string> methodNames = declaration.Members
            .OfType<MethodDeclarationSyntax>()
            .Select(method => method.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> delegateNames = declaration.DescendantNodes()
            .OfType<VariableDeclarationSyntax>()
            .Where(variable => IsDelegateLikeType(variable.Type))
            .SelectMany(variable => variable.Variables)
            .Select(variable => variable.Identifier.ValueText)
            .Concat(declaration.DescendantNodes()
                .OfType<ParameterSyntax>()
                .Where(parameter => IsDelegateLikeType(parameter.Type))
                .Select(parameter => parameter.Identifier.ValueText))
            .ToHashSet(StringComparer.Ordinal);

        foreach (AssignmentExpressionSyntax assignment in declaration.DescendantNodes()
                     .OfType<AssignmentExpressionSyntax>()
                     .Where(item => item.IsKind(SyntaxKind.AddAssignmentExpression)))
        {
            if (assignment.Left is not MemberAccessExpressionSyntax member)
            {
                continue;
            }

            string eventName = member.Name.Identifier.ValueText;
            string? handler = GetEventHandler(assignment.Right, eventName, methodNames, delegateNames);
            if (handler is null)
            {
                continue;
            }

            part.EventWiring.Add(new EventWireEntry
            {
                Part = part.Path,
                Target = Normalize(member.Expression),
                Event = eventName,
                Handler = handler
            });
            if (handler != "<lambda>")
            {
                part.EventHandlers.Add(handler);
            }
        }

        foreach (InvocationExpressionSyntax invocation in declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!TryGetRoutedEventWire(invocation, methodNames, delegateNames, out string? target, out string? eventName, out string? handler))
            {
                continue;
            }

            part.EventWiring.Add(new EventWireEntry
            {
                Part = part.Path,
                Target = target,
                Event = eventName,
                Handler = handler
            });
            if (handler != "<lambda>")
            {
                part.EventHandlers.Add(handler);
            }
        }

        foreach (MethodDeclarationSyntax method in declaration.Members.OfType<MethodDeclarationSyntax>())
        {
            if (method.ParameterList.Parameters.Count == 2
                && method.ParameterList.Parameters[1].Type?.ToString().EndsWith("EventArgs", StringComparison.Ordinal) == true)
            {
                part.EventHandlers.Add(method.Identifier.ValueText);
            }
        }
    }

    private static string? GetEventHandler(
        ExpressionSyntax expression,
        string eventName,
        IReadOnlySet<string> methodNames,
        IReadOnlySet<string> delegateNames) =>
        expression switch
        {
            AnonymousFunctionExpressionSyntax => "<lambda>",
            IdentifierNameSyntax identifier when methodNames.Contains(identifier.Identifier.ValueText)
                || delegateNames.Contains(identifier.Identifier.ValueText)
                || LooksLikeEventHandlerName(identifier.Identifier.ValueText)
                || (IsPotentialEventName(eventName) && char.IsUpper(identifier.Identifier.ValueText[0]))
                => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax access when methodNames.Contains(access.Name.Identifier.ValueText)
                || delegateNames.Contains(access.Name.Identifier.ValueText)
                || LooksLikeEventHandlerName(access.Name.Identifier.ValueText)
                || (IsPotentialEventName(eventName) && char.IsUpper(access.Name.Identifier.ValueText[0]))
                => access.Name.Identifier.ValueText,
            ObjectCreationExpressionSyntax creation when IsDelegateLikeType(creation.Type)
                && creation.ArgumentList?.Arguments.FirstOrDefault()?.Expression is ExpressionSyntax handler
                => GetEventHandler(handler, eventName, methodNames, delegateNames),
            CastExpressionSyntax cast when IsDelegateLikeType(cast.Type)
                => GetEventHandler(cast.Expression, eventName, methodNames, delegateNames),
            ParenthesizedExpressionSyntax parenthesized
                => GetEventHandler(parenthesized.Expression, eventName, methodNames, delegateNames),
            _ => null
        };

    private static bool LooksLikeEventHandlerName(string name) =>
        name.Length > 0
        && (name.Contains('_', StringComparison.Ordinal)
            || name.EndsWith("Handler", StringComparison.Ordinal)
            || name.EndsWith("Changed", StringComparison.Ordinal)
            || name.EndsWith("Click", StringComparison.Ordinal)
            || name.EndsWith("Load", StringComparison.Ordinal)
            || name.EndsWith("Closed", StringComparison.Ordinal)
            || name.EndsWith("Selected", StringComparison.Ordinal));

    private static bool IsPotentialEventName(string name) =>
        name.EndsWith("Changed", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Changing", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Click", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Down", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Up", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Enter", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Leave", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Load", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Closed", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Closing", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Opened", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Opening", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Tick", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Validated", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Validating", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("DropDown", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Resize", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Paint", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Scroll", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Applied", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Requested", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Pressed", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Released", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Tapped", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Moved", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Cleared", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Update", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Updated", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Focus", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Activated", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Deactivated", StringComparison.OrdinalIgnoreCase);

    private static bool IsDelegateLikeType(TypeSyntax? type)
    {
        string typeName = type?.ToString() ?? string.Empty;
        return typeName.Contains("EventHandler", StringComparison.Ordinal)
            || typeName.Contains("Action", StringComparison.Ordinal)
            || typeName.Contains("Func", StringComparison.Ordinal)
            || typeName.EndsWith("Delegate", StringComparison.Ordinal);
    }

    private static void ExtractMenus(TypeDeclarationSyntax declaration, MutablePart part)
    {
        Dictionary<string, string> fieldTypes = declaration.Members.OfType<FieldDeclarationSyntax>()
            .SelectMany(field => field.Declaration.Variables.Select(variable => new
            {
                Name = variable.Identifier.ValueText,
                Type = field.Declaration.Type.ToString(),
            }))
            .ToDictionary(field => field.Name, field => field.Type, StringComparer.Ordinal);
        HashSet<string> menuNames = fieldTypes
            .Where(field => field.Value.EndsWith("ToolStripMenuItem", StringComparison.Ordinal)
                || field.Value.EndsWith("ContextMenuStrip", StringComparison.Ordinal)
                || field.Value.EndsWith("MenuItem", StringComparison.Ordinal)
                || field.Value.EndsWith("ContextMenu", StringComparison.Ordinal))
            .Select(field => field.Key)
            .ToHashSet(StringComparer.Ordinal);

        foreach (InvocationExpressionSyntax invocation in declaration
                     .DescendantNodes(node => node == declaration || node is not TypeDeclarationSyntax)
                     .OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax call
                || call.Expression is not MemberAccessExpressionSyntax collection
                || collection.Name.Identifier.ValueText is not ("Items" or "DropDownItems")
                || call.Name.Identifier.ValueText is not ("Add" or "AddRange" or "Insert"))
            {
                continue;
            }

            string parent = Normalize(collection.Expression);
            if (!menuNames.Contains(parent))
            {
                continue;
            }

            List<string> children = ExtractCollectionItems(invocation).ToList();
            for (int index = 0; index < children.Count; index++)
            {
                string child = children[index];
                part.Menus.Add(new MenuEntry
                {
                    Part = part.Path,
                    Parent = parent,
                    Order = index,
                    Name = child,
                    Kind = fieldTypes.TryGetValue(child, out string? childType)
                        && (childType.EndsWith("ToolStripSeparator", StringComparison.Ordinal)
                            || childType.EndsWith("Separator", StringComparison.Ordinal))
                            ? "separator"
                            : "item"
                });
            }
        }
    }

    private static IEnumerable<string> ExtractCollectionItems(InvocationExpressionSyntax invocation)
    {
        foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
        {
            foreach (ExpressionSyntax expression in FlattenCollection(argument.Expression))
            {
                if (expression is IdentifierNameSyntax identifier)
                {
                    yield return identifier.Identifier.ValueText;
                }
                else if (expression is MemberAccessExpressionSyntax member)
                {
                    yield return member.Name.Identifier.ValueText;
                }
            }
        }
    }

    private static IEnumerable<ExpressionSyntax> FlattenCollection(ExpressionSyntax expression) =>
        expression switch
        {
            ArrayCreationExpressionSyntax array when array.Initializer is not null => array.Initializer.Expressions,
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions,
            CollectionExpressionSyntax collection => collection.Elements
                .OfType<ExpressionElementSyntax>().Select(element => element.Expression),
            _ => [expression]
        };

    private static void ExtractHotkeys(TypeDeclarationSyntax declaration, MutablePart part)
    {
        foreach (MethodDeclarationSyntax method in declaration.Members.OfType<MethodDeclarationSyntax>()
                     .Where(item => item.Identifier.ValueText.Contains("Command", StringComparison.Ordinal)))
        {
            foreach (SwitchLabelSyntax label in method.DescendantNodes().OfType<SwitchLabelSyntax>())
            {
                if (label is CaseSwitchLabelSyntax caseLabel)
                {
                    part.HotkeyCommandIds.Add(Normalize(caseLabel.Value));
                }
            }
        }

        foreach (InvocationExpressionSyntax invocation in declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            string methodName = invocation.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                _ => string.Empty
            };
            if (methodName is not ("ExecuteCommand" or "GetShortcutKeys"))
            {
                continue;
            }

            foreach (ArgumentSyntax argument in invocation.ArgumentList.Arguments)
            {
                if (!IsSelectedHotkeyCommand(argument.Expression))
                {
                    part.HotkeyCommandIds.Add(Normalize(argument.Expression));
                }
            }
        }
    }

    private static bool IsSelectedHotkeyCommand(ExpressionSyntax expression)
    {
        if (expression is not MemberAccessExpressionSyntax access
            || access.Expression is not IdentifierNameSyntax selection
            || access.Name.Identifier.ValueText != "CommandCode"
            || access.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Body is not { } body)
        {
            return false;
        }

        // A configured HotkeyCommand supplies its ID at runtime, after key dispatch.
        return body.DescendantNodes().OfType<LocalDeclarationStatementSyntax>().Any(declaration =>
            declaration.SpanStart < access.SpanStart
            && declaration.Parent is BlockSyntax scope && scope.Span.Contains(access.Span)
            && IsHotkeyCommandType(declaration.Declaration.Type)
            && declaration.Declaration.Variables.Any(variable => variable.Identifier.ValueText == selection.Identifier.ValueText));

        static bool IsHotkeyCommandType(TypeSyntax type)
            => (type is NullableTypeSyntax nullable ? nullable.ElementType : type) is
                IdentifierNameSyntax { Identifier.ValueText: "HotkeyCommand" }
                or QualifiedNameSyntax { Right.Identifier.ValueText: "HotkeyCommand" };
    }

    private static void ExtractSettings(TypeDeclarationSyntax declaration, MutablePart part)
    {
        HashSet<string> settingsSources = declaration.DescendantNodes()
            .OfType<VariableDeclarationSyntax>()
            .Where(item => IsSettingsSourceType(item.Type))
            .SelectMany(item => item.Variables)
            .Select(item => item.Identifier.ValueText)
            .Concat(declaration.DescendantNodes().OfType<ParameterSyntax>()
                .Where(item => IsSettingsSourceType(item.Type))
                .Select(item => item.Identifier.ValueText))
            .ToHashSet(StringComparer.Ordinal);

        foreach (MemberAccessExpressionSyntax access in declaration.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access.Expression is IdentifierNameSyntax identifier
                && identifier.Identifier.ValueText == "AppSettings")
            {
                part.Settings.Add(new SettingEntry
                {
                    Part = part.Path,
                    Key = access.Name.Identifier.ValueText,
                    Access = IsWritten(access) ? "write" : "read"
                });
            }
        }

        foreach (InvocationExpressionSyntax invocation in declaration.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax call)
            {
                continue;
            }

            string receiver = call.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => string.Empty
            };
            bool appSettingsCall = receiver == "AppSettings";
            bool settingsSourceCall = settingsSources.Contains(receiver);
            string method = call.Name.Identifier.ValueText;
            if ((!appSettingsCall && !settingsSourceCall)
                || (!method.StartsWith("Get", StringComparison.Ordinal)
                    && !method.StartsWith("Set", StringComparison.Ordinal)))
            {
                continue;
            }

            ArgumentSyntax? keyArgument = invocation.ArgumentList.Arguments.FirstOrDefault();
            if (keyArgument is null)
            {
                continue;
            }

            part.Settings.Add(new SettingEntry
            {
                Part = part.Path,
                Key = $"{method}:{Normalize(keyArgument.Expression)}",
                Access = method.StartsWith("Set", StringComparison.Ordinal) ? "write" : "read"
            });
        }
    }

    private static bool IsSettingsSourceType(TypeSyntax? type) =>
        type?.ToString().TrimEnd('?').EndsWith("ISettingsSource", StringComparison.Ordinal) == true;

    private static bool IsWritten(SyntaxNode node)
    {
        SyntaxNode? current = node;
        while (current.Parent is MemberAccessExpressionSyntax parent)
        {
            current = parent;
        }

        return (current.Parent is AssignmentExpressionSyntax assignment && assignment.Left == current)
            || (current.Parent is PrefixUnaryExpressionSyntax prefix
                && (prefix.IsKind(SyntaxKind.PreIncrementExpression)
                    || prefix.IsKind(SyntaxKind.PreDecrementExpression)))
            || (current.Parent is PostfixUnaryExpressionSyntax postfix
                && (postfix.IsKind(SyntaxKind.PostIncrementExpression)
                    || postfix.IsKind(SyntaxKind.PostDecrementExpression)));
    }

    private static void ExtractTranslationStrings(
        TypeDeclarationSyntax declaration,
        string className,
        MutablePart part)
    {
        foreach (FieldDeclarationSyntax field in declaration.Members.OfType<FieldDeclarationSyntax>()
                     .Where(item => item.Declaration.Type.ToString().EndsWith("TranslationString", StringComparison.Ordinal)))
        {
            foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            {
                part.TranslationStrings.Add(new TranslationStringEntry
                {
                    Part = part.Path,
                    Name = variable.Identifier.ValueText,
                    Initializer = Normalize(variable.Initializer?.Value)
                });
                part.TranslationKeys.Add(NewTranslationKey(
                    $"{variable.Identifier.ValueText}.Text",
                    $"{part.Path}:{className}.{variable.Identifier.ValueText}"));
            }
        }
    }

    private static bool TryGetRoutedEventWire(
        InvocationExpressionSyntax invocation,
        IReadOnlySet<string> methodNames,
        IReadOnlySet<string> delegateNames,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out string? target,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out string? eventName,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out string? handler)
    {
        target = null;
        eventName = null;
        handler = null;
        if (invocation.Expression is not MemberAccessExpressionSyntax access)
        {
            return false;
        }

        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
        string methodName = access.Name.Identifier.ValueText;
        ExpressionSyntax? handlerExpression;
        if (methodName == "AddHandler" && arguments.Count >= 2)
        {
            target = Normalize(access.Expression);
            eventName = Normalize(arguments[0].Expression);
            if (eventName.EndsWith("Event", StringComparison.Ordinal))
            {
                eventName = eventName[..^"Event".Length];
            }

            handlerExpression = arguments[1].Expression;
        }
        else if (methodName.StartsWith("Add", StringComparison.Ordinal)
                 && methodName.EndsWith("Handler", StringComparison.Ordinal)
                 && arguments.Count >= 2)
        {
            target = Normalize(arguments[0].Expression);
            eventName = methodName["Add".Length..^"Handler".Length];
            handlerExpression = arguments[1].Expression;
        }
        else
        {
            return false;
        }

        handler = GetEventHandler(handlerExpression, eventName, methodNames, delegateNames);
        return handler is not null;
    }

    private static void ExtractExplicitTranslationKeys(
        TypeDeclarationSyntax declaration,
        string className,
        MutablePart part)
    {
        foreach (InvocationExpressionSyntax invocation in declaration.DescendantNodes()
                     .OfType<InvocationExpressionSyntax>())
        {
            string invokedName = invocation.Expression switch
            {
                MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                _ => string.Empty
            };
            SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
            if (invokedName != "AddTranslationItem"
                || arguments.Count < 4
                || GetStaticTranslationName(arguments[0].Expression) != className
                || !IsExplicitTranslationSource(arguments[3].Expression))
            {
                continue;
            }

            string? itemName = GetStaticTranslationName(arguments[1].Expression);
            string? propertyName = GetStaticTranslationName(arguments[2].Expression);
            if (string.IsNullOrWhiteSpace(itemName)
                || propertyName is not ("Text" or "HeaderText"))
            {
                continue;
            }

            part.TranslationKeys.Add(NewTranslationKey(
                $"{itemName}.Text",
                $"{part.Path}:{className}.{itemName}"));
        }
    }

    private static string? GetStaticTranslationName(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return literal.Token.ValueText;
        }

        if (expression is InvocationExpressionSyntax nameOf
            && nameOf.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" }
            && nameOf.ArgumentList.Arguments.Count == 1)
        {
            return nameOf.ArgumentList.Arguments[0].Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                _ => null
            };
        }

        return null;
    }

    private static bool IsExplicitTranslationSource(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return true;
        }

        return IsStringEmpty(expression);
    }

    private static bool IsStringEmpty(ExpressionSyntax expression)
    {
        return expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty" } member
            && (member.Expression is PredefinedTypeSyntax { Keyword.ValueText: "string" }
                || member.Expression is IdentifierNameSyntax { Identifier.ValueText: "String" });
    }

    private static void ExtractDesignerTranslationKeys(
        TypeDeclarationSyntax declaration,
        string className,
        MutablePart part)
    {
        AssignmentExpressionSyntax[] assignments = declaration.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToArray();
        foreach (AssignmentExpressionSyntax assignment in assignments)
        {
            if (assignment.Left is not MemberAccessExpressionSyntax access
                || GetControlName(access.Expression) is not { Length: > 0 } control)
            {
                continue;
            }

            if (access.Name.Identifier.ValueText == "Visible" && !assignment.Right.IsKind(SyntaxKind.FalseLiteralExpression))
            {
                part.PotentiallyVisibleColumns.Add($"{control}.Text");
            }

            if (access.Name.Identifier.ValueText == "Text"
                && assignment.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is not null
                && assignment.Right.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                    .Any(name => name.Identifier.ValueText == $"_{control}"))
            {
                // A constructor can compose a caption from its catalog-backed TranslationString.
                part.RuntimeTranslatedCaptions.Add($"{control}.Text");
            }
        }

        if (!part.Path.EndsWith(".Designer.cs", StringComparison.Ordinal))
        {
            return;
        }

        // GenerateMember=false controls are constructor locals. The runtime extractor enumerates fields.
        MethodDeclarationSyntax? initialize = declaration.Members.OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(method => method.Identifier.ValueText == "InitializeComponent");
        HashSet<string> localNames = initialize?.Body?.Statements.OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(statement => statement.Declaration.Variables)
            .Select(variable => variable.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal) ?? [];

        HashSet<string> gridColumns = declaration.Members.OfType<FieldDeclarationSyntax>()
            .Where(field => IsDataGridColumn(field.Declaration.Type))
            .SelectMany(field => field.Declaration.Variables)
            .Select(variable => variable.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

        foreach (AssignmentExpressionSyntax assignment in assignments)
        {
            if (assignment.Left is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var property } access)
            {
                continue;
            }

            string control = GetControlName(access.Expression);
            if (property == "Visible" && assignment.Right.IsKind(SyntaxKind.FalseLiteralExpression) && gridColumns.Contains(control))
            {
                // The WinForms translation service projects HeaderText only for a visible DataGridView column.
                part.HiddenColumnCaptionKeys.Add($"{control}.Text");
            }

            if (property is not ("Text" or "HeaderText" or "Watermark")
                || assignment.Right.IsKind(SyntaxKind.NullLiteralExpression)
                || (GetStaticTranslationName(assignment.Right) is { } text && !text.Any(char.IsLetter))
                || IsStringEmpty(assignment.Right))
            {
                continue;
            }

            if (access.Expression is IdentifierNameSyntax local && localNames.Contains(local.Identifier.ValueText)
                && assignment.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Span == initialize?.Span)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(control) && !control.StartsWith("_NO_TRANSLATE_", StringComparison.Ordinal))
            {
                part.ControlTranslationKeys.Add(NewTranslationKey(
                    $"{control}.{(property == "Watermark" ? property : "Text")}",
                    $"{part.Path}:{className}.{control}"));
            }
        }

        static string GetControlName(ExpressionSyntax expression) => expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => string.Empty
        };

        static bool IsDataGridColumn(TypeSyntax type)
        {
            string name = type is QualifiedNameSyntax qualified ? qualified.Right.Identifier.ValueText : type.ToString();
            return name.StartsWith("DataGridView", StringComparison.Ordinal) && name.EndsWith("Column", StringComparison.Ordinal);
        }
    }

    private static void ReadAxaml(
        string root,
        string file,
        string typeName,
        IReadOnlySet<string> englishKeys,
        List<MutablePart> parts,
        string? originalCodeFile = null)
    {
        XDocument document;
        try
        {
            document = XDocument.Load(file, LoadOptions.SetLineInfo);
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or IOException)
        {
            throw new InvalidDataException($"Could not parse AXAML '{file}': {exception.Message}", exception);
        }

        XElement? rootElement = document.Root;
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        if (rootElement is null)
        {
            return;
        }

        string relativePath = NormalizePath(Path.GetRelativePath(root, file));
        XAttribute? declaredClass = rootElement.Attribute(x + "Class");
        if (declaredClass?.Value != typeName)
        {
            if (declaredClass is null && originalCodeFile is not null
                && IsAbstractDesignerMarker(root, relativePath, typeName, rootElement, originalCodeFile))
            {
                parts.Add(new MutablePart(relativePath) { IsAbstractDesignerMarker = true });
            }

            return;
        }

        MutablePart part = new(relativePath);
        part.DesignerProperties.AddRange(DesignerPropertyInventory.FromMarkup(rootElement, relativePath));
        foreach (XComment comment in rootElement.DescendantNodes().OfType<XComment>())
        {
            string text = comment.Value.Trim();
            if (SyntaxFacts.IsValidIdentifier(text) && comment.NextNode is XElement element && element.Attribute(x + "Name") is not null)
            {
                part.Comments.Add(new CommentEntry
                {
                    Part = part.Path,
                    Anchor = "method:InitializeComponent()",
                    Placement = "body",
                    Order = part.Comments.Count,
                    Kind = "singleLine",
                    Line = ((IXmlLineInfo)comment).LineNumber,
                    Text = text,
                });
            }
        }

        Dictionary<XElement, string> menuNames = [];
        foreach (XElement element in rootElement.DescendantsAndSelf())
        {
            string? name = (string?)element.Attribute(x + "Name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            string kind = element.Name.LocalName;
            string accessibility = (string?)element.Attribute(x + "FieldModifier") ?? "private";

            // AXAML x:Name generates the field that the WinForms Designer declares explicitly.
            part.Members.Add(NewMember(part.Path, part.Members.Count, "field", name, accessibility, $"{kind} {name}"));
            XElement[] contentChildren = element.Elements().Take(2).ToArray();
            string? nestedText = kind != "Panel"
                && contentChildren.Length == 1
                && (contentChildren[0].Name.LocalName == "TextBlock"
                    || (contentChildren[0].Name.LocalName == "AccessText"
                        && kind is "RadioButton" or "CheckBox" or "Button" or "ToggleButton" or "Label" or "ContentControl"))
                ? (string?)contentChildren[0].Attribute("Text")
                : null;
            bool translateText = !element.Attributes().Any(attribute =>
                (attribute.Name.LocalName == "TranslateText"
                    || attribute.Name.LocalName.EndsWith(".TranslateText", StringComparison.Ordinal))
                && string.Equals(attribute.Value, "False", StringComparison.OrdinalIgnoreCase));
            string? text = (string?)element.Attribute("Header") ?? (string?)element.Attribute("Content")
                ?? (string?)element.Attribute("Text") ?? nestedText;
            string? translatedProperty = translateText && text?.Any(char.IsLetter) is true ? "Text"
                : ((string?)element.Attribute("Watermark"))?.Any(char.IsLetter) is true ? "Watermark" : null;
            if (translatedProperty is not null && !name.StartsWith("_NO_TRANSLATE_", StringComparison.Ordinal))
            {
                part.ControlTranslationKeys.Add(new TranslationKeyEntry
                {
                    Key = $"{name}.{translatedProperty}",
                    Origin = $"{part.Path}:{kind}",
                    InEnglishCatalog = englishKeys.Contains($"{name}.{translatedProperty}")
                });
            }

            if (IsMenuContainerElement(kind))
            {
                menuNames[element] = name;
            }
        }

        foreach ((XElement element, string parent) in menuNames)
        {
            int order = 0;
            foreach (XElement child in element.Elements()
                         .Where(child => IsMenuItemElement(child.Name.LocalName)
                             || IsMenuSeparatorElement(child.Name.LocalName)))
            {
                string? childName = (string?)child.Attribute(x + "Name");
                if (string.IsNullOrWhiteSpace(childName))
                {
                    string anonymousKind = IsMenuSeparatorElement(child.Name.LocalName) ? "separator" : "menuitem";
                    childName = $"<{anonymousKind}:{order}>";
                }

                part.Menus.Add(new MenuEntry
                {
                    Part = part.Path,
                    Parent = parent,
                    Order = order++,
                    Name = childName,
                    Kind = IsMenuSeparatorElement(child.Name.LocalName) ? "separator" : "item"
                });
            }
        }

        parts.Add(part);
    }

    private static bool IsMenuContainerElement(string localName) =>
        localName is "ContextMenu" or "ContextMenuStrip" or "WinFormsMenuFlyout" || IsMenuItemElement(localName);

    private static bool IsMenuItemElement(string localName) =>
        localName is "MenuItem" or "ToolStripMenuItem" or "CopyContextMenuItem" or "CopyPathsToolStripMenuItem";

    private static bool IsMenuSeparatorElement(string localName) =>
        localName is "Separator" or "ToolStripSeparator";

    // parity-scaffolding: Verifies an uncompiled placeholder for the corresponding abstract Designer part.
    private static bool IsAbstractDesignerMarker(string root, string relativePath, string typeName, XElement marker, string originalCodeFile)
    {
        XNamespace avalonia = "https://github.com/avaloniaui";
        string className = typeName[(typeName.LastIndexOf('.') + 1)..];
        if (marker.Name != avalonia + "UserControl"
            || marker.HasElements
            || !string.IsNullOrWhiteSpace(marker.Value)
            || marker.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration)
            || Path.GetFileName(relativePath) != $"{className}.axaml")
        {
            return false;
        }

        string codeFile = Path.Combine(root, relativePath + ".cs");
        string projectFile = Path.Combine(root, Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) + ".csproj");
        if (!File.Exists(projectFile) || !IsAbstractPartial(originalCodeFile, typeName) || !IsAbstractPartial(codeFile, typeName))
        {
            return false;
        }

        XElement[] xamlItems = [.. XDocument.Load(projectFile).Descendants("AvaloniaXaml")];
        int removalIndex = Array.FindLastIndex(xamlItems, item =>
            item.Attribute("Remove") is XAttribute remove
            && NormalizePath(remove.Value) == relativePath
            && item.AncestorsAndSelf().All(element => element.Attribute("Condition") is null));

        // A later Include could make the marker an active XAML item again.
        return removalIndex >= 0 && xamlItems.Skip(removalIndex + 1).All(item => item.Attribute("Include") is null);
    }

    // parity-scaffolding: Checks the matched code-behind declaration before accepting a classless marker.
    private static bool IsAbstractPartial(string file, string typeName)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        CompilationUnitSyntax code = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
        return code.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(declaration =>
            GetTypeName(declaration) == typeName
            && declaration.Modifiers.Any(SyntaxKind.AbstractKeyword)
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
    }

    private static TranslationKeyEntry NewTranslationKey(string key, string origin) =>
        new()
        {
            Key = key,
            Origin = origin,
            InEnglishCatalog = false
        };

    private static string GetExpectedTwinPath(string path, string className, bool hasDesignerPart)
    {
        string fileName = Path.GetFileName(path);
        string directory = NormalizePath(Path.GetDirectoryName(path) ?? string.Empty);
        string twinFileName = fileName switch
        {
            var name when name == $"{className}.cs" && hasDesignerPart => $"{className}.axaml.cs",
            var name when name == $"{className}.Designer.cs" => $"{className}.axaml",
            _ => fileName
        };
        return string.IsNullOrEmpty(directory) ? twinFileName : $"{directory}/{twinFileName}";
    }

    private static string GetAccessibility(SyntaxTokenList modifiers)
    {
        string[] accessibility = modifiers
            .Where(token => token.Kind() is
                SyntaxKind.PublicKeyword
                or SyntaxKind.PrivateKeyword
                or SyntaxKind.ProtectedKeyword
                or SyntaxKind.InternalKeyword)
            .Select(token => token.ValueText)
            .ToArray();
        return accessibility.Length == 0 ? "private" : string.Join(" ", accessibility);
    }

    private static string Normalize(SyntaxNode? node) => node is null ? string.Empty : Normalize(node.ToString());

    private static string Normalize(string value) =>
        string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    // parity-scaffolding: Accumulates facts while one source part is being visited.
    private sealed class MutablePart(string path)
    {
        public string Path { get; } = path;

        public bool IsAbstractDesignerMarker { get; init; }

        public bool SuppressControlTranslations { get; init; }

        public List<MemberEntry> Members { get; } = [];

        public List<EventWireEntry> EventWiring { get; } = [];

        public List<string> EventHandlers { get; } = [];

        public List<MenuEntry> Menus { get; } = [];

        public List<string> HotkeyCommandIds { get; } = [];

        public List<SettingEntry> Settings { get; } = [];

        public List<TranslationStringEntry> TranslationStrings { get; } = [];

        public List<TranslationKeyEntry> TranslationKeys { get; } = [];

        public List<TranslationKeyEntry> ControlTranslationKeys { get; } = [];

        public HashSet<string> PotentiallyVisibleColumns { get; } = new(StringComparer.Ordinal);

        public HashSet<string> HiddenColumnCaptionKeys { get; } = new(StringComparer.Ordinal);

        public HashSet<string> RuntimeTranslatedCaptions { get; } = new(StringComparer.Ordinal);

        public List<CommentEntry> Comments { get; } = [];

        public List<DesignerPropertyEntry> DesignerProperties { get; } = [];
    }
}
