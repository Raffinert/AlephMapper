#nullable enable

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    // The generated text is parsed again, and there the first ':' outside brackets ends the expression
    // of an interpolation and starts its format string. Inlined bodies, lowered switches and qualified
    // names can all introduce one, so check the rewritten expression rather than each rewrite.
    public override SyntaxNode? VisitInterpolation(InterpolationSyntax node)
    {
        var rewritten = (InterpolationSyntax)base.VisitInterpolation(node)!;
        return HasExposedColon(rewritten.Expression)
            ? rewritten.WithExpression(ParenthesizedExpression(rewritten.Expression.WithoutTrivia())
                .WithTriviaFrom(rewritten.Expression))
            : rewritten;
    }

    private static bool HasExposedColon(ExpressionSyntax expression)
    {
        var depth = 0;
        foreach (var token in expression.DescendantTokens())
        {
            switch (token.Kind())
            {
                case SyntaxKind.OpenParenToken:
                case SyntaxKind.OpenBracketToken:
                case SyntaxKind.OpenBraceToken:
                    depth++;
                    break;
                case SyntaxKind.CloseParenToken:
                case SyntaxKind.CloseBracketToken:
                case SyntaxKind.CloseBraceToken:
                    depth--;
                    break;
                case SyntaxKind.ColonToken:
                case SyntaxKind.ColonColonToken:
                    if (depth == 0)
                        return true;
                    break;
            }
        }

        return false;
    }
}

#nullable restore
