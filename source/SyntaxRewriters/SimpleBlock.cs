#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Recognizes a body that has the same meaning as one expression: variables that are never changed, <c>if</c> statements
/// that end with <c>return</c> or <c>throw</c>, and a final <c>return</c>.
/// </summary>
internal static class SimpleBlock
{
    public static bool IsSupported(BlockSyntax block) =>
        Returns(block).Any() && IsSupported(block.Statements, 0, block);

    public static IEnumerable<ReturnStatementSyntax> Returns(SyntaxNode node) => node
        .DescendantNodesAndSelf(static child => child is StatementSyntax or ElseClauseSyntax)
        .OfType<ReturnStatementSyntax>();

    private static bool IsSupported(IReadOnlyList<StatementSyntax> statements, int index, BlockSyntax body)
    {
        if (index >= statements.Count) return false;
        var isLast = index == statements.Count - 1;
        return statements[index] switch
        {
            LocalDeclarationStatementSyntax declaration => IsSupported(declaration, body) && IsSupported(statements, index + 1, body),
            // A conditional expression cannot throw in both branches.
            IfStatementSyntax { Else: { } otherwise } conditional => isLast && IsBranch(conditional.Statement, body) &&
                IsBranch(otherwise.Statement, body) && Returns(conditional).Any(),
            IfStatementSyntax conditional => IsBranch(conditional.Statement, body) && IsSupported(statements, index + 1, body) &&
                statements.Skip(index).SelectMany(Returns).Any(),
            BlockSyntax block => isLast && IsSupported(block.Statements, 0, body),
            ThrowStatementSyntax { Expression: not null } => isLast,
            ReturnStatementSyntax { Expression: { } value } => isLast && value is not RefExpressionSyntax,
            _ => false
        };
    }

    private static bool IsBranch(StatementSyntax statement, BlockSyntax body) => IsSupported([statement], 0, body);

    private static bool IsSupported(LocalDeclarationStatementSyntax declaration, BlockSyntax body) =>
        declaration.UsingKeyword.IsKind(SyntaxKind.None) && declaration.Declaration.Type is not RefTypeSyntax &&
        declaration.Declaration.Variables.All(variable =>
            variable.Initializer?.Value is { } value and not (InitializerExpressionSyntax or AnonymousFunctionExpressionSyntax or
                StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax) &&
            // The variable of a pattern or an 'out' argument can be used after the declaration.
            !value.DescendantNodesAndSelf().Any(static node => node is SingleVariableDesignationSyntax) &&
            !IsChanged(variable.Identifier.ValueText, body));

    private static bool IsChanged(string variable, BlockSyntax body) => body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
        name.Identifier.ValueText == variable && IsWritten(name));

    /// <summary>Whether the code around the variable or field changes it, or can change it through a reference.</summary>
    public static bool IsWritten(ExpressionSyntax target) => target.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Left == target && assignment.Parent is not InitializerExpressionSyntax,
        ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None),
        RefExpressionSyntax => true,
        PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax =>
            target.Parent.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression or
                SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression or SyntaxKind.AddressOfExpression,
        _ => false
    };
}
