using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: retain each flagged token, even when several calls use the same API or source line.
internal sealed record PlatformSite(string Path, int Line, int Column, string Api, string Code, bool RequiresFlatpak, bool Conditional, string? OperatingSystem)
{
    internal static PlatformSite From(IdentifierNameSyntax identifier)
    {
        SyntaxTree tree = identifier.SyntaxTree;
        LinePosition position = identifier.GetLocation().GetLineSpan().StartLinePosition;
        string name = identifier.Identifier.ValueText;
        string code = tree.GetText().Lines[position.Line].ToString().Trim();
        bool confined = name is "Clipboard" or "ClipboardUtil" or "IClipboard"
            or "NativePicker" or "IStorageProvider" or "StorageProvider"
            or "Launcher" or "OpenFolder" or "OpenUri" or "OpenUrl" or "OsShellUtil" or "ShellExecute"
            or "GitExecutable" or "HostGitExecutable" or "RunGitCmd" or "RunGitCommand" or "RunGitCommandAsync"
            or "IHostProcessLauncher" or "Process" or "ProcessStartInfo" or "RunDetached" or "StartProcess"
            or "TerminalLauncher" or "Plink" or "PuttyTools";

        // A sequence point on a conditional expression may fire without evaluating the flagged operand.
        bool conditional = identifier.Ancestors().TakeWhile(node => node is not StatementSyntax).Any(node => node switch
        {
            ConditionalAccessExpressionSyntax access => access.WhenNotNull.Span.Contains(identifier.Span),
            ConditionalExpressionSyntax alternative => !alternative.Condition.Span.Contains(identifier.Span),
            BinaryExpressionSyntax binary when binary.Kind() is SyntaxKind.LogicalAndExpression
                or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression => binary.Right.Span.Contains(identifier.Span),
            SwitchExpressionArmSyntax => true,
            _ => false,
        });

        return new PlatformSite(tree.FilePath, position.Line + 1, position.Character + 1, name, code, confined, conditional, RequiredSystem(identifier));
    }

    // A guard is itself a measured site. Only its dominated operations inherit the restriction.
    private static string? RequiredSystem(IdentifierNameSyntax site)
    {
        foreach (SyntaxNode node in site.Ancestors())
        {
            string? system = node switch
            {
                IfStatementSyntax branch when branch.Statement.Span.Contains(site.Span) => Guard(branch.Condition, true),
                IfStatementSyntax branch when branch.Else?.Span.Contains(site.Span) == true => Guard(branch.Condition, false),
                ConditionalExpressionSyntax choice when !choice.Condition.Span.Contains(site.Span) =>
                    Guard(choice.Condition, choice.WhenTrue.Span.Contains(site.Span)),
                BinaryExpressionSyntax binary when binary.Right.Span.Contains(site.Span)
                    && binary.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression =>
                    Guard(binary.Left, binary.IsKind(SyntaxKind.LogicalAndExpression)),
                BlockSyntax block => AfterReturn(block, site),
                _ => null,
            };
            if (system is not null)
            {
                return system;
            }

            if (node is LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax or BaseMethodDeclarationSyntax)
            {
                break;
            }
        }

        return null;
    }

    private static string? AfterReturn(BlockSyntax block, SyntaxNode site)
    {
        foreach (StatementSyntax statement in block.Statements)
        {
            if (statement.SpanStart >= site.SpanStart)
            {
                break;
            }

            if (statement is IfStatementSyntax { Else: null } branch
                && branch.Statement.Span.End <= site.SpanStart
                && branch.Statement is ReturnStatementSyntax or ThrowStatementSyntax
                    or BlockSyntax { Statements: [ReturnStatementSyntax or ThrowStatementSyntax] }
                && Guard(branch.Condition, false) is { } system)
            {
                return system;
            }
        }

        return null;
    }

    private static string? Guard(ExpressionSyntax condition, bool taken)
    {
        return condition switch
        {
            ParenthesizedExpressionSyntax group => Guard(group.Expression, taken),
            PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.LogicalNotExpression) => Guard(unary.Operand, !taken),
            BinaryExpressionSyntax binary when binary.IsKind(taken ? SyntaxKind.LogicalAndExpression : SyntaxKind.LogicalOrExpression) =>
                Guard(binary.Left, taken) ?? Guard(binary.Right, taken),
            _ => condition.ToString() switch
            {
                "OperatingSystem.IsWindows()" or "AppPlatform.IsWindows" => taken ? "windows" : "linux",
                "OperatingSystem.IsLinux()" or "AppPlatform.IsLinux" => taken ? "linux" : "windows",
                "OperatingSystem.IsMacOS()" or "AppPlatform.IsMacOS" when taken => "macos",
                _ => null,
            },
        };
    }
}
