#nullable enable

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.SyntaxRewriters;

/// <summary>Answers the questions that decide how a null-conditional operator is generated.</summary>
internal static class NullConditionalAnalyzer
{
    public const string RepeatableLinqCallAnnotation = "AlephMapper.RepeatableLinqCall";

    /// <summary>
    /// Returns whether the value is used where the compiler converts <c>int</c> to <c>int?</c> itself, or where both
    /// types give the same result.
    /// </summary>
    public static bool AcceptsNonNullableValue(ConditionalAccessExpressionSyntax node, SemanticModel model, bool isRootBody)
    {
        ExpressionSyntax value = node;
        // In A?.B?.Number, the inner access is the result of the outer one and is used in the same place.
        while (value.Parent is ParenthesizedExpressionSyntax ||
               (value.Parent is ConditionalAccessExpressionSyntax outer && outer.WhenNotNull == value))
        {
            value = (ExpressionSyntax)value.Parent;
        }

        switch (value.Parent)
        {
            case AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression):
                return assignment.Right == value;

            // The body of an inlined helper can end up in any context, so only the body of the mapping itself qualifies.
            case ArrowExpressionClauseSyntax or ReturnStatementSyntax:
                return isRootBody;

            case BinaryExpressionSyntax binary when binary.Kind() is
                SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or
                SyntaxKind.LessThanExpression or SyntaxKind.LessThanOrEqualExpression or
                SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression:
                var other = model.GetTypeInfo(binary.Left == value ? binary.Right : binary.Left).Type;
                return other is { IsValueType: true, OriginalDefinition.SpecialType: not SpecialType.System_Nullable_T };

            default:
                return false;
        }
    }

    /// <summary>Returns the member names from the source parameter to the expression, including through <c>?.</c>.</summary>
    public static IReadOnlyList<string>? TryGetSourcePath(
        ExpressionSyntax expression, IParameterSymbol source, SemanticModel model)
    {
        switch (expression)
        {
            case IdentifierNameSyntax identifier:
                return SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier).Symbol, source) ? [] : null;
            case ParenthesizedExpressionSyntax parenthesized:
                return TryGetSourcePath(parenthesized.Expression, source, model);
            case ConditionalAccessExpressionSyntax conditional:
                return TryGetSourcePath(conditional.WhenNotNull, source, model);
            case MemberAccessExpressionSyntax access:
                return Append(TryGetSourcePath(access.Expression, source, model), access.Name);
            case MemberBindingExpressionSyntax binding:
                var owner = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                    .First(conditional => conditional.WhenNotNull.Span.Contains(binding.Span));
                return Append(TryGetSourcePath(owner.Expression, source, model), binding.Name);
            default:
                return null;
        }

        static IReadOnlyList<string>? Append(IReadOnlyList<string>? path, SimpleNameSyntax name) =>
            path is null ? null : [.. path, name.Identifier.ValueText];
    }

    public static bool CanSafelyRepeat(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax => true,
            LiteralExpressionSyntax => true,
            ThisExpressionSyntax => true,
            BaseExpressionSyntax => true,
            MemberAccessExpressionSyntax memberAccess => CanSafelyRepeat(memberAccess.Expression),
            MemberBindingExpressionSyntax => true,
            InvocationExpressionSyntax invocation => invocation.DescendantNodesAndSelf().All(CanRepeatInQuery),
            ParenthesizedExpressionSyntax parenthesized => CanSafelyRepeat(parenthesized.Expression),
            CastExpressionSyntax cast => CanSafelyRepeat(cast.Expression),
            PostfixUnaryExpressionSyntax postfix
                when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) =>
                    CanSafelyRepeat(postfix.Operand),
            ConditionalAccessExpressionSyntax conditional =>
                CanSafelyRepeat(conditional.Expression) &&
                CanSafelyRepeat(conditional.WhenNotNull),
            // Nested null-conditional rewriting synthesizes stable ternaries and
            // null checks. Recognize them rather than rejecting the same stable
            // receiver merely because the syntax has already been lowered.
            ConditionalExpressionSyntax conditional =>
                CanSafelyRepeat(conditional.Condition) &&
                CanSafelyRepeat(conditional.WhenTrue) &&
                CanSafelyRepeat(conditional.WhenFalse),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) ||
                binary.IsKind(SyntaxKind.NotEqualsExpression) ||
                binary.IsKind(SyntaxKind.CoalesceExpression) ||
                binary.IsKind(SyntaxKind.LogicalAndExpression) ||
                binary.IsKind(SyntaxKind.LogicalOrExpression) =>
                    CanSafelyRepeat(binary.Left) && CanSafelyRepeat(binary.Right),
            _ => false
        };
    }

    // Inside a LINQ query, reject only the nodes that can run arbitrary code.
    private static bool CanRepeatInQuery(SyntaxNode node) => node switch
    {
        InvocationExpressionSyntax => node.HasAnnotations(RepeatableLinqCallAnnotation),
        BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax or AssignmentExpressionSyntax => false,
        _ => !node.IsKind(SyntaxKind.PreIncrementExpression) && !node.IsKind(SyntaxKind.PreDecrementExpression) &&
             !node.IsKind(SyntaxKind.PostIncrementExpression) && !node.IsKind(SyntaxKind.PostDecrementExpression)
    };

    /// <summary>
    /// Returns whether the call is a LINQ operator that gives the same result when it is repeated. The rewritten tree
    /// has no symbols, so the answer is stored in an annotation while the original call is still available.
    /// </summary>
    public static bool IsRepeatableLinqCall(
        InvocationExpressionSyntax original, InvocationExpressionSyntax rewritten, SemanticModel model)
    {
        if (original.SyntaxTree != model.SyntaxTree ||
            model.GetSymbolInfo(original).Symbol is not IMethodSymbol { Name: not "Shuffle" } method ||
            method.ContainingType is not { Name: "Enumerable" or "Queryable" } type ||
            type.ContainingNamespace.ToDisplayString() != "System.Linq")
        {
            return false;
        }

        // A method group or a delegate variable hides the code it runs, so only lambdas can be checked.
        var arguments = original.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            var isFunction = model.GetTypeInfo(arguments[i].Expression).ConvertedType is { } argumentType &&
                (argumentType.TypeKind == TypeKind.Delegate ||
                 argumentType is INamedTypeSymbol { Name: "Expression", IsGenericType: true });
            if (!isFunction)
            {
                continue;
            }

            var value = rewritten.ArgumentList.Arguments[i].Expression;
            while (value is ParenthesizedExpressionSyntax parenthesized)
            {
                value = parenthesized.Expression;
            }

            if (value is not LambdaExpressionSyntax)
            {
                return false;
            }
        }

        return true;
    }
}
