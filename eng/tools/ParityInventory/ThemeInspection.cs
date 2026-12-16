using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Trace paint values across every mapped partial, including Designer assignments.
internal sealed partial record ThemeInspection(string[] Views, string[] Issues, string[] OriginalLiterals, bool CustomDrawing)
{
    private const string Dynamic = "{DynamicResource ";
    private const string Static = "{StaticResource ";

    internal static ThemeInspection Inspect(
        IReadOnlyDictionary<string, string> files,
        IReadOnlyDictionary<string, string> originals,
        IEnumerable<string> unresolved)
    {
        SortedSet<string> issues = new(unresolved, StringComparer.Ordinal);
        SortedSet<string> citations = new(StringComparer.Ordinal);
        List<string> views = [];
        Dictionary<(string Element, string Property), (uint? Color, string Location)> source = [];
        HashSet<(string Element, string Property)> runtime = [];
        bool drawing = false;
        foreach ((string path, string text) in originals.OrderByDescending(pair => IsDesigner(pair.Key)))
        {
            SyntaxNode root = CSharpSyntaxTree.ParseText(text).GetRoot();
            foreach (AssignmentExpressionSyntax assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (Target(assignment.Left) is not { } target || !IsPaint(target.Property))
                {
                    continue;
                }

                // Runtime colors supersede the Designer. Several possible runtime colors need a state-specific review.
                if (!IsDesigner(path) && runtime.Add(target))
                {
                    source.Remove(target);
                }

                uint? color = Literal(assignment.Right);
                if (source.TryGetValue(target, out var previous) && previous.Color != color)
                {
                    color = null;
                }

                source[target] = (color, $"{path}:{Line(assignment)}");
            }

            // ColorHelper assigns ForeColor from the current background, even when the Designer supplied a literal.
            foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (Target(call.Expression) is { Property: "SetForeColorForBackColor" } helper)
                {
                    string element = call.ArgumentList.Arguments.Count == 0
                        ? helper.Element
                        : Element(call.ArgumentList.Arguments[0].Expression);
                    runtime.Add((element, "Foreground"));
                    source[(element, "Foreground")] = (null, $"{path}:{Line(call)}");
                }
            }
        }

        foreach ((string path, string text) in files)
        {
            if (path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                views.Add(path);
                CheckMarkup(path, text);
            }
            else if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                CheckCode(path, text);
            }
            else
            {
                issues.Add($"{path} has no paint inspection.");
            }
        }

        return new([.. views.Order(StringComparer.Ordinal)], [.. issues], [.. citations], drawing);

        void CheckCode(string path, string text)
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(text);
            if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            {
                issues.Add($"{path} could not be parsed.");
            }

            SemanticModel? model = null;
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (node is IdentifierNameSyntax { Identifier.ValueText: "DrawingContext" }
                    or MethodDeclarationSyntax { Identifier.ValueText: "Render" or "OnPaint" or "OnRender" })
                {
                    drawing = true;
                }

                if (node is UsingDirectiveSyntax { Alias: { } alias, Name: { } imported }
                    && imported.ToString().Split('.').Last() is "Color" or "Colors" or "Brushes" or "SolidColorBrush"
                    && alias.Name.Identifier.ValueText is not ("DrawingColor" or "MediaColor" or "Color"))
                {
                    issues.Add($"{path}:{Line(node)} untraced color alias {node}");
                }

                if (node is AssignmentExpressionSyntax assignment && IsPaint(Name(assignment.Left))
                    && !IsShared(assignment.Right) && !IsResourceAssignment(assignment) && !CopiesFlag(assignment))
                {
                    CheckValue($"{path}:{Line(node)}", Target(assignment.Left), Literal(assignment.Right), assignment.Right.ToString());
                }
                else if (node is ExpressionSyntax value && (IsColorExpression(value)
                    || (value is LiteralExpressionSyntax { Token.Value: string textValue } && HexColor().IsMatch(textValue))))
                {
                    AssignmentExpressionSyntax? parent = value.Ancestors().OfType<AssignmentExpressionSyntax>().FirstOrDefault();
                    if (parent is not null && IsPaint(Name(parent.Left)) && Literal(parent.Right).HasValue)
                    {
                        continue;
                    }

                    issues.Add($"{path}:{Line(value)} untraced paint {value}");
                }
            }

            bool CopiesFlag(AssignmentExpressionSyntax assignment)
            {
                // A setting such as RunInBackground also matches the paint suffix. Only exclude
                // Boolean values. An unresolved property name alone must never bypass inspection.
                if (!Name(assignment.Left).EndsWith("Background", StringComparison.Ordinal))
                {
                    return false;
                }

                if (assignment.Right is BinaryExpressionSyntax comparison && comparison.IsKind(SyntaxKind.EqualsExpression)
                    && comparison.Right is LiteralExpressionSyntax { Token.Value: bool })
                {
                    return true;
                }

                if (assignment.Right is not MemberAccessExpressionSyntax other || Name(assignment.Left) != Name(other))
                {
                    return false;
                }

                model ??= CSharpCompilation.Create("PaintInspection", [tree], [MetadataReference.CreateFromFile(typeof(bool).Assembly.Location)])
                    .GetSemanticModel(tree);
                return model.GetTypeInfo(assignment.Left).Type?.SpecialType == SpecialType.System_Boolean
                    || model.GetTypeInfo(other).Type?.SpecialType == SpecialType.System_Boolean;
            }
        }

        void CheckMarkup(string path, string text)
        {
            XDocument document;
            try
            {
                document = XDocument.Parse(text, LoadOptions.SetLineInfo);
            }
            catch (XmlException exception)
            {
                issues.Add($"{path} {exception.Message}");
                return;
            }

            foreach (XElement element in document.Descendants())
            {
                string? name = element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value;
                string? setter = element.Attribute("Property")?.Value;
                foreach (XAttribute attr in element.Attributes())
                {
                    string property = attr.Name.LocalName == "Value" && setter is not null ? setter : attr.Name.LocalName;
                    if (IsPaint(property))
                    {
                        CheckAttribute(attr, property, attr.Value);
                    }
                }

                if (!element.HasElements && IsPaint(element.Name.LocalName) && !string.IsNullOrWhiteSpace(element.Value))
                {
                    CheckAttribute(element, element.Name.LocalName, element.Value);
                }

                void CheckAttribute(IXmlLineInfo location, string property, string value)
                {
                    if ((value.StartsWith(Dynamic, StringComparison.Ordinal) || value.StartsWith(Static, StringComparison.Ordinal))
                        && ThemeReference().IsMatch(value))
                    {
                        return;
                    }

                    CheckValue($"{path}:{location.LineNumber}", name is null ? null : (name, property), ParseColor(value), value);
                }
            }
        }

        void CheckValue(string location, (string Element, string Property)? target, uint? color, string value)
        {
            if (target is { } identity && color is uint literal
                && source.TryGetValue(identity, out var reference) && reference.Color == literal)
            {
                citations.Add($"{location} {identity.Element}.{identity.Property} #{literal:X8} matches {reference.Location}");
                return;
            }

            issues.Add($"{location} untraced paint {value}");
        }
    }

    [GeneratedRegex(@"^#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")]
    private static partial Regex HexColor();

    private static bool IsColorExpression(ExpressionSyntax value)
        => value switch
        {
            MemberAccessExpressionSyntax member when Name(member.Expression) is "Colors" or "Brushes" or "Color" or "MediaColor" or "DrawingColor"
                => member.Parent is not InvocationExpressionSyntax call || call.Expression != member,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }
                => Name(member.Expression) is "Color" or "MediaColor" or "DrawingColor" or "Brush" or "SolidColorBrush",
            ObjectCreationExpressionSyntax creation => creation.Type.ToString().Split('.').Last() is "Color" or "SolidColorBrush" or "MediaColor" or "DrawingColor"
                && !IsShared(creation),
            _ => false,
        };

    private static bool IsDesigner(string path) => path.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsPaint(string name)
        => name is "Fill" or "Stroke" or "OpacityMask"
            || name.EndsWith("Background", StringComparison.Ordinal) || name.EndsWith("Foreground", StringComparison.Ordinal)
            || name.EndsWith("Brush", StringComparison.Ordinal) || name.EndsWith("Color", StringComparison.Ordinal);

    private static bool IsResourceAssignment(AssignmentExpressionSyntax assignment)
    {
        // Trace a direct, guarded lookup. Reject a different output variable or an intervening reassignment.
        if (assignment.Right is not IdentifierNameSyntax brush
            || assignment.Parent is not ExpressionStatementSyntax { Parent: BlockSyntax block } statement
            || block.Statements.FirstOrDefault() != statement
            || block.Parent is not IfStatementSyntax { Condition: BinaryExpressionSyntax condition } guard
            || guard.Statement != block || !condition.IsKind(SyntaxKind.LogicalAndExpression)
            || condition.Right is not IsPatternExpressionSyntax { Expression: IdentifierNameSyntax resource } test
            || test.Pattern is not DeclarationPatternSyntax { Type: IdentifierNameSyntax type, Designation: SingleVariableDesignationSyntax resolved }
            || type.Identifier.ValueText != "IBrush"
            || resolved.Identifier.ValueText != brush.Identifier.ValueText)
        {
            return false;
        }

        ExpressionSyntax lookup = condition.Left;
        if (lookup is BinaryExpressionSyntax andAlso && andAlso.IsKind(SyntaxKind.LogicalAndExpression))
        {
            lookup = andAlso.Right;
        }

        return lookup is InvocationExpressionSyntax call
            && call.Expression.ToString() == "ResourceNodeExtensions.TryFindResource"
            && call.ArgumentList.Arguments is [_, { Expression: LiteralExpressionSyntax { Token.Value: string key } }, var result]
            && result.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)
            && result.Expression is DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax output }
            && output.Identifier.ValueText == resource.Identifier.ValueText
            && ThemeReference().IsMatch("{DynamicResource " + key + "}");
    }

    private static bool IsShared(ExpressionSyntax value)
        => value.IsKind(SyntaxKind.NullLiteralExpression)
            || (value is InvocationExpressionSyntax invocation
                && Name(invocation.Expression) is "GetThemeColor" or "ResolveAppColor" or "ResolveSystemColor")
            || (value is InvocationExpressionSyntax palette
                && palette.Expression.ToString() == "AvaloniaThemeResources.DashboardPaletteBrush"
                && palette.ArgumentList.Arguments is [_, { Expression: LiteralExpressionSyntax { Token.Value: string roleName } }]
                && roleName is "LogoBackground" or "StartBackground" or "ContributeBackground" or "LinkForeground"
                    or "LinkHoverForeground" or "Heading" or "Branch" or "HeaderBackground" or "SearchBackground")
            || (value is InvocationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var argument }] } call
                && call.Expression.ToString() switch
                {
                    "AvaloniaThemeResources.ToMediaColor" => argument is InvocationExpressionSyntax nested
                        && nested.Expression.ToString() is "AvaloniaThemeResources.ResolveSystemColor"
                            or "AvaloniaThemeResources.ResolveAppColor" or "AvaloniaThemeResources.GetThemeColor"
                        && IsShared(argument),

                    // DashboardTheme is sealed and its two immutable palettes own the tiled image.
                    "AvaloniaThemeResources.DashboardBackdrop" => argument is IdentifierNameSyntax,
                    "AvaloniaThemeResources.GetThemeBrush" => argument is LiteralExpressionSyntax { Token.Value: string key }
                        && ThemeReference().IsMatch("{DynamicResource " + key + "}"),
                    "AvaloniaThemeResources.ResolveSystemBrush" => argument is MemberAccessExpressionSyntax role
                        && role.Expression.ToString() is "KnownColor" or "System.Drawing.KnownColor"
                        && Enum.TryParse(role.Name.Identifier.ValueText, out System.Drawing.KnownColor known)
                        && System.Drawing.Color.FromKnownColor(known).IsSystemColor,
                    _ => false,
                })
            || (value is ObjectCreationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var color }] }
                && IsShared(color));

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static uint? Literal(ExpressionSyntax expression)
    {
        if (expression is ObjectCreationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var inner }] } creation
            && creation.Type.ToString().Split('.').Last() == "SolidColorBrush")
        {
            return Literal(inner);
        }

        if (expression is MemberAccessExpressionSyntax member && Name(member.Expression) is "Colors" or "Brushes" or "Color" or "MediaColor" or "DrawingColor")
        {
            return ParseColor(Name(member));
        }

        if (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax method, ArgumentList.Arguments: var args }
            && Name(method.Expression) is "Color" or "MediaColor" or "DrawingColor")
        {
            if (Name(method) == "Parse" && args is [{ Expression: LiteralExpressionSyntax literal }])
            {
                return ParseColor(literal.Token.ValueText);
            }

            if (Name(method) is "FromRgb" or "FromArgb" && args.Count is 3 or 4)
            {
                uint result = args.Count == 3 ? 255u : 0u;
                foreach (ArgumentSyntax arg in args)
                {
                    if (arg.Expression is not LiteralExpressionSyntax { Token.Value: int component } || component is < 0 or > 255)
                    {
                        return null;
                    }

                    result = (result << 8) | (uint)component;
                }

                return result;
            }
        }

        return null;
    }

    private static string Name(ExpressionSyntax expression)
        => expression is MemberAccessExpressionSyntax member ? member.Name.Identifier.ValueText : expression.ToString();

    private static uint? ParseColor(string value)
    {
        if (value.StartsWith('#') && value.Length is 7 or 9
            && uint.TryParse(value.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
        {
            return value.Length == 7 ? argb | 0xff000000 : argb;
        }

        Color color = Color.FromName(value);
        return color.IsKnownColor && !color.IsSystemColor ? unchecked((uint)color.ToArgb()) : null;
    }

    [GeneratedRegex(@"^\{(?:Dynamic|Static)Resource GitExtensions\w+(?:Brush|Color)\}$")]
    private static partial Regex ThemeReference();

    private static (string Element, string Property)? Target(ExpressionSyntax left)
    {
        if (left is not MemberAccessExpressionSyntax member)
        {
            return null;
        }

        return (Element(member.Expression), Name(left) switch
        {
            "ForeColor" => "Foreground",
            "BackColor" => "Background",
            _ => Name(left),
        });
    }

    private static string Element(ExpressionSyntax expression)
    {
        string element = expression.ToString();
        return element.StartsWith("this.", StringComparison.Ordinal) ? element[5..] : element;
    }
}
