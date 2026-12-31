#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Turns a body with variables and early returns into one expression: a variable is replaced with its value, and
/// <c>if (condition) return a; return b;</c> becomes <c>condition ? a : b</c>.
/// </summary>
internal sealed partial class InliningResolver
{
    /// <summary>Rewrites the body of a mapping as one expression.</summary>
    public ExpressionSyntax VisitBody(MappingAnalysis mapping)
    {
        if (mapping.Body is not BlockSyntax block) return (ExpressionSyntax)Visit(mapping.Body)!;

        // A conditional expression needs a common type, which 'return' statements do not.
        var isHelper = _context.CallStack.Count > 0;
        var castsReturns = isHelper || options.Target != GenerationTarget.Update &&
            (mapping.ReturnType.IsValueType || ReturnedValues(block).Skip(1).Any());
        return LowerStatements(block.Statements, 0, block, mapping.ReturnType, castsReturns);
    }

    private static IEnumerable<ExpressionSyntax> ReturnedValues(BlockSyntax block) => SimpleBlock.Returns(block)
        .Select(static statement => statement.Expression!).Where(static value => !IsNullOrDefault(value));

    private static bool IsNullOrDefault(ExpressionSyntax value) =>
        Unwrap(value) is LiteralExpressionSyntax literal &&
        (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression));

    private ExpressionSyntax LowerStatements(IReadOnlyList<StatementSyntax> statements, int index, BlockSyntax body,
        ITypeSymbol returnType, bool castsReturns, ExpressionSyntax? cause = null)
    {
        switch (statements[index])
        {
            case LocalDeclarationStatementSyntax declaration:
                foreach (var variable in declaration.Declaration.Variables) BindVariable(variable, body);
                return LowerStatements(statements, index + 1, body, returnType, castsReturns, cause);

            case IfStatementSyntax conditional:
                var condition = VisitClean(conditional.Condition);
                if (condition is ConditionalExpressionSyntax or AssignmentExpressionSyntax)
                    condition = ParenthesizedExpression(condition);
                var whenTrue = LowerStatements([conditional.Statement], 0, body, returnType, castsReturns, condition);
                var whenFalse = conditional.Else is { } otherwise
                    ? LowerStatements([otherwise.Statement], 0, body, returnType, castsReturns, condition)
                    : LowerStatements(statements, index + 1, body, returnType, castsReturns, condition);
                return CreateConditional(condition, whenTrue, whenFalse, multiline: true);

            case BlockSyntax block:
                return LowerStatements(block.Statements, 0, body, returnType, castsReturns, cause);

            case ThrowStatementSyntax { Expression: { } exception }:
                return CurrentTarget == GenerationTarget.Expression && cause is not null
                    ? CreateThrowCall(cause, exception, returnType)
                    : ThrowExpression(Token(SyntaxKind.ThrowKeyword).WithTrailingTrivia(Space), VisitClean(exception).WithoutLeadingTrivia());

            default:
                var original = ((ReturnStatementSyntax)statements[index]).Expression!;
                var value = VisitClean(original);
                if (!castsReturns || IsNullOrDefault(original)) return value;
                var info = model.GetTypeInfo(original);
                return info.Type is null && Unwrap(original) is not (ConditionalExpressionSyntax or SwitchExpressionSyntax) ||
                       SymbolEqualityComparer.Default.Equals(info.Type, returnType)
                    ? value
                    : CastExpression(ParseTypeName(TypeName(returnType)), ParenthesizedExpression(value));
        }
    }

    private void BindVariable(VariableDeclaratorSyntax variable, BlockSyntax body)
    {
        if (model.GetDeclaredSymbol(variable) is not ILocalSymbol symbol) return;

        var original = variable.Initializer!.Value;
        var value = PreserveArgumentConversion(original, VisitClean(original), symbol.Type);
        var uses = body.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(name => name.Identifier.ValueText == symbol.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, symbol))
            .ToArray();
        // The code of a lambda can run many times.
        var isRepeated = uses.Length > 1 ||
                         uses.Any(name => name.Ancestors().TakeWhile(node => node != body).Any(static node => node is AnonymousFunctionExpressionSyntax));
        if (isRepeated && !NullConditionalAnalyzer.CanSafelyRepeat(value))
            _context.UnsupportedVariables.Add((variable.GetLocation(), symbol.Name, "is used more than once, but its value cannot be calculated again with the same result"));
        if (value.FullSpan.Length > InliningContext.MaxInlinedLength)
        {
            _context.UnsupportedVariables.Add((variable.GetLocation(), symbol.Name, "has a value that is too large to replace the variable"));
            value = LiteralExpression(SyntaxKind.DefaultLiteralExpression);
        }
        _patternVariables[symbol] = value;
    }

    /// <summary>
    /// An expression tree can call a method that throws. The method also receives the value that led to the exception:
    /// without a value of the query, EF Core would call it once, before the query.
    /// </summary>
    private ExpressionSyntax CreateThrowCall(ExpressionSyntax cause, ExpressionSyntax exception, ITypeSymbol type) =>
        InvocationExpression(
            ParseExpression("global::AlephMapper.ExpressionThrow.Throw<" + TypeName(type) + ">"),
            ArgumentList(SeparatedList([Argument(cause), Argument(VisitClean(exception))],
                [Token(TriviaList(), SyntaxKind.CommaToken, TriviaList(Space))])));
}
