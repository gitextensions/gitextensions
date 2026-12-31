using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Recognizes the source categories eligible for an exact WinForms-only review.
internal static class WinFormsOnlyMemberClassifier
{
    public static bool IsCandidate(MemberDeclarationSyntax member)
        => member switch
        {
            FieldDeclarationSyntax field => IsGdiField(field)
                || IsKnownType(field.Declaration.Type, "System.Windows.Forms", "BindingSource", "ToolTip")
                || (field.Parent is StructDeclarationSyntax rect && IsWin32Rect(rect)),
            ConstructorDeclarationSyntax constructor => constructor.Parent is ClassDeclarationSyntax owner && IsWin32SafeHandle(owner),
            ClassDeclarationSyntax type => IsWin32SafeHandle(type),
            StructDeclarationSyntax type => IsWin32Rect(type),
            MethodDeclarationSyntax method => IsWindowsImport(method) || IsWindowMessageHandler(method)
                || IsPaintHandler(method) || IsGdiOnlyDispose(method)
                || (method.Identifier.ValueText == "ReleaseHandle"
                    && method.Parent is ClassDeclarationSyntax handle && IsWin32SafeHandle(handle)),
            _ => false
        };

    private static bool IsGdiField(FieldDeclarationSyntax field)
    {
        TypeSyntax type = field.Declaration.Type is NullableTypeSyntax nullable ? nullable.ElementType : field.Declaration.Type;
        type = type is ArrayTypeSyntax array ? array.ElementType : type;
        return IsKnownType(type, "System.Drawing", "Brush", "SolidBrush", "Pen", "Font")
            || IsKnownType(type, "System.Drawing.Drawing2D", "LinearGradientBrush", "PathGradientBrush", "HatchBrush");
    }

    private static bool IsGdiOnlyDispose(MethodDeclarationSyntax method)
    {
        if (method.Identifier.ValueText != "Dispose" || method.Parent is not TypeDeclarationSyntax owner)
        {
            return false;
        }

        HashSet<string> gdiFields = owner.Members.OfType<FieldDeclarationSyntax>()
            .Where(IsGdiField).SelectMany(field => field.Declaration.Variables)
            .Select(variable => variable.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        return method.ExpressionBody is { Expression: var expression }
            ? DisposesField(expression)
            : method.Body is { Statements.Count: > 0 } body
                && body.Statements.All(statement => statement is ExpressionStatementSyntax call && DisposesField(call.Expression));

        bool DisposesField(ExpressionSyntax expression)
        {
            if (expression is InvocationExpressionSyntax call
                && call.Expression is MemberAccessExpressionSyntax access)
            {
                return call.ArgumentList.Arguments.Count == 0 && access.Name.Identifier.ValueText == "Dispose"
                    && gdiFields.Contains(access.Expression.ToString());
            }

            return expression is ConditionalAccessExpressionSyntax conditional
                && conditional.WhenNotNull is InvocationExpressionSyntax conditionalCall
                && conditionalCall.Expression is MemberBindingExpressionSyntax binding
                && conditionalCall.ArgumentList.Arguments.Count == 0 && binding.Name.Identifier.ValueText == "Dispose"
                && gdiFields.Contains(conditional.Expression.ToString());
        }
    }

    private static bool IsPaintHandler(MethodDeclarationSyntax method)
        => method.ReturnType is PredefinedTypeSyntax result && result.Keyword.IsKind(SyntaxKind.VoidKeyword)
            && (((method.Identifier.ValueText.Contains("Paint", StringComparison.Ordinal)
                    || method.Identifier.ValueText.Contains("Draw", StringComparison.Ordinal))
                && method.ParameterList.Parameters.Count is 1 or 2
                && IsKnownType(method.ParameterList.Parameters.Last().Type, "System.Windows.Forms",
                    "PaintEventArgs", "DrawTreeNodeEventArgs", "DrawListViewItemEventArgs",
                    "DrawListViewSubItemEventArgs", "DrawListViewColumnHeaderEventArgs", "DataGridViewCellPaintingEventArgs"))
                || (method.Identifier.ValueText == "Paint" && method.ParameterList.Parameters is [var graphics, var bounds]
                    && IsKnownType(graphics.Type, "System.Drawing", "Graphics")
                    && IsKnownType(bounds.Type, "System.Drawing", "Rectangle", "RectangleF")));

    private static bool IsWindowMessageHandler(MethodDeclarationSyntax method)
        => method.Identifier.ValueText == "WndProc" && method.Modifiers.Any(SyntaxKind.OverrideKeyword)
            && method.ParameterList.Parameters is [var message] && message.Modifiers.Any(SyntaxKind.RefKeyword)
            && IsKnownType(message.Type, "System.Windows.Forms", "Message");

    private static bool IsWin32Rect(StructDeclarationSyntax rect)
        => rect.Identifier.ValueText == "RECT"
            && rect.Members is [FieldDeclarationSyntax, FieldDeclarationSyntax, FieldDeclarationSyntax, FieldDeclarationSyntax]
            && rect.Members.Cast<FieldDeclarationSyntax>().All(field =>
                field.Declaration.Type is PredefinedTypeSyntax input && input.Keyword.IsKind(SyntaxKind.IntKeyword)
                && field.Declaration.Variables.Count == 1)
            && rect.Members.Cast<FieldDeclarationSyntax>().Select(field => field.Declaration.Variables[0].Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal).SetEquals(["Left", "Top", "Right", "Bottom"])
            && rect.Parent is TypeDeclarationSyntax owner
            && owner.Members.OfType<MethodDeclarationSyntax>().Any(method => IsWindowMessageHandler(method)
                && method.DescendantNodes().OfType<TypeOfExpressionSyntax>().Any(type => type.Type.ToString() == "RECT"));

    private static bool IsWin32SafeHandle(ClassDeclarationSyntax type)
    {
        if (type.BaseList?.Types.Any(baseType => IsKnownType(baseType.Type, "Microsoft.Win32.SafeHandles",
            "SafeHandleZeroOrMinusOneIsInvalid", "SafeHandleMinusOneIsInvalid")) != true
            || type.Parent is not TypeDeclarationSyntax owner)
        {
            return false;
        }

        HashSet<string> nativeImports = owner.Members.OfType<MethodDeclarationSyntax>().Where(IsWindowsImport)
            .Select(method => method.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        return type.Members.OfType<MethodDeclarationSyntax>()
            .Any(method => method.Identifier.ValueText == "ReleaseHandle"
                && method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
                    call.Expression is IdentifierNameSyntax name && nativeImports.Contains(name.Identifier.ValueText)));
    }

    private static bool IsWindowsImport(MethodDeclarationSyntax method)
        => (method.Modifiers.Any(SyntaxKind.ExternKeyword) || method.Modifiers.Any(SyntaxKind.PartialKeyword))
            && method.AttributeLists.SelectMany(list => list.Attributes)
            .Any(attribute => IsKnownType(attribute.Name, "System.Runtime.InteropServices",
                    "DllImport", "DllImportAttribute", "LibraryImport", "LibraryImportAttribute")
                && attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax dll
                && dll.Token.ValueText is "user32.dll" or "gdi32.dll" or "shell32.dll" or "comctl32.dll" or "kernel32.dll");

    private static bool IsKnownType(TypeSyntax? type, string @namespace, params string[] names)
    {
        if (type is NullableTypeSyntax nullable)
        {
            type = nullable.ElementType;
        }

        if (type is IdentifierNameSyntax identifier)
        {
            string name = identifier.Identifier.ValueText;
            UsingDirectiveSyntax? alias = identifier.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()
                .SelectMany(space => space.Usings)
                .Concat(identifier.SyntaxTree.GetCompilationUnitRoot().Usings)
                .FirstOrDefault(directive => directive.Alias?.Name.Identifier.ValueText == name);
            if (alias is not null)
            {
                return IsKnownQualifiedName(alias.NamespaceOrType);
            }

            // C# projects may supply framework namespaces through implicit or global usings.
            return names.Contains(name, StringComparer.Ordinal) && !HasLocalTypeName(identifier, name);
        }

        return IsKnownQualifiedName(type);

        bool IsKnownQualifiedName(TypeSyntax? candidate)
        {
            string? fullName = candidate?.ToString();
            return names.Any(name => fullName == $"{@namespace}.{name}" || fullName == $"global::{@namespace}.{name}");
        }
    }

    private static bool HasLocalTypeName(IdentifierNameSyntax identifier, string name)
    {
        foreach (SyntaxNode scope in identifier.Ancestors())
        {
            SyntaxList<MemberDeclarationSyntax> members = scope switch
            {
                TypeDeclarationSyntax type => type.Members,
                BaseNamespaceDeclarationSyntax space => space.Members,
                CompilationUnitSyntax unit => unit.Members,
                _ => default
            };

            if (members.OfType<BaseTypeDeclarationSyntax>().Any(type => type.Identifier.ValueText == name)
                || (scope is TypeDeclarationSyntax genericType && genericType.TypeParameterList?.Parameters
                    .Any(parameter => parameter.Identifier.ValueText == name) == true)
                || (scope is MethodDeclarationSyntax genericMethod && genericMethod.TypeParameterList?.Parameters
                    .Any(parameter => parameter.Identifier.ValueText == name) == true))
            {
                return true;
            }
        }

        return false;
    }
}
