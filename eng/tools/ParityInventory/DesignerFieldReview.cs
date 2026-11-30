using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: Checks whether a missing field was private, allocated, and used only for Designer initialization.
internal static class DesignerFieldReview
{
    public static bool IsUnused(SourceInventory original, string typeName, MemberEntry member)
    {
        bool allocated = false;
        bool beganInitialization = false;
        bool endedInitialization = false;
        foreach (SourcePart part in original.Parts)
        {
            string file = Path.Combine(original.Root, part.Path);
            CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
            if (root.DescendantTrivia().Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia)
                    && SyntaxFactory.ParseTokens(trivia.ToString()).Any(token => token.ValueText == member.Name)))
            {
                return false;
            }

            foreach (TypeDeclarationSyntax type in root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                         .Where(type => SourceInventoryReader.GetTypeName(type) == typeName))
            {
                BlockSyntax? designerBody = null;
                if (part.Path == member.Part)
                {
                    VariableDeclaratorSyntax[] declarations = type.Members.OfType<FieldDeclarationSyntax>()
                        .Where(field => !field.Modifiers.Any(SyntaxKind.StaticKeyword) && !field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
                        .SelectMany(field => field.Declaration.Variables)
                        .Where(variable => variable.Identifier.ValueText == member.Name && variable.Initializer is null).ToArray();
                    designerBody = type.Members.OfType<MethodDeclarationSyntax>()
                        .SingleOrDefault(method => method.Identifier.ValueText == "InitializeComponent" && method.ParameterList.Parameters.Count == 0)?.Body;
                    if (declarations.Length != 1 || designerBody is null)
                    {
                        return false;
                    }
                }

                foreach (IdentifierNameSyntax identifier in type.DescendantNodes().OfType<IdentifierNameSyntax>()
                             .Where(identifier => identifier.Identifier.ValueText == member.Name))
                {
                    ExpressionStatementSyntax? statement = identifier.Ancestors().OfType<ExpressionStatementSyntax>().FirstOrDefault();
                    if (designerBody is null || statement is null || statement.Parent != designerBody)
                    {
                        return false;
                    }

                    ExpressionSyntax reference = QualifyField(identifier);
                    if (!allocated && IsAllocation(statement.Expression, reference))
                    {
                        allocated = true;
                    }
                    else if (allocated && IsPropertyAssignment(statement.Expression, reference))
                    {
                        continue;
                    }
                    else if (allocated && !beganInitialization && IsInitializationCall(statement.Expression, reference, "BeginInit"))
                    {
                        beganInitialization = true;
                    }
                    else if (beganInitialization && !endedInitialization && IsInitializationCall(statement.Expression, reference, "EndInit"))
                    {
                        endedInitialization = true;
                    }
                    else
                    {
                        return false;
                    }
                }
            }
        }

        return allocated && beganInitialization == endedInitialization;
    }

    private static ExpressionSyntax QualifyField(IdentifierNameSyntax identifier) =>
        identifier.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == identifier
            ? access
            : identifier;

    private static bool IsAllocation(ExpressionSyntax statement, ExpressionSyntax reference) =>
        statement is AssignmentExpressionSyntax assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
        && assignment.Left == reference && assignment.Right is BaseObjectCreationExpressionSyntax { Initializer: null } creation
        && creation.ArgumentList?.Arguments.Count == 0;

    private static bool IsPropertyAssignment(ExpressionSyntax statement, ExpressionSyntax reference) =>
        statement is AssignmentExpressionSyntax assignment && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression)
        && assignment.Left is MemberAccessExpressionSyntax access && access.Expression == reference;

    private static bool IsInitializationCall(ExpressionSyntax statement, ExpressionSyntax reference, string methodName) =>
        statement is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call
        && call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == methodName
        && Unwrap(access.Expression) is CastExpressionSyntax cast && cast.Type.ToString() == "System.ComponentModel.ISupportInitialize"
        && Unwrap(cast.Expression) == reference;

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression) =>
        expression is ParenthesizedExpressionSyntax parentheses ? Unwrap(parentheses.Expression) : expression;
}
