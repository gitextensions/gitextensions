using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace GitExtensions.ParityInventory;

// parity-scaffolding: retain each flagged token, even when several calls use the same API or source line.
internal sealed record PlatformSite(string Path, int Line, int Column, string Api, string Code, bool RequiresFlatpak, bool Conditional)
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

        return new PlatformSite(tree.FilePath, position.Line + 1, position.Character + 1, name, code, confined, conditional);
    }
}
