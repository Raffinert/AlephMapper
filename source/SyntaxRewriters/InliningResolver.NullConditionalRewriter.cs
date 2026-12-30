#nullable enable
using AlephMapper.Adaptation;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Rewrites null-conditional operators based on the specified policy. Apply to expressions only.
/// </summary>
internal partial class InliningResolver
{
    private readonly Stack<ExpressionSyntax> _conditionalAccessExpressionsStack = new();

    public override SyntaxNode? VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
    {
        try
        {
            if (rewriteSupport == NullConditionalRewrite.None)
            {
                if (!forUpdateMethod)
                {
                    _context.UnsupportedNullConditionals.Add(new UnsupportedNullConditionalInfo(node));
                }

                _conditionalAccessExpressionsStack.Push(node.Expression);
                var rewritten = (ExpressionSyntax)base.VisitConditionalAccessExpression(node)!;
                var annotated = rewritten.GetAnnotatedNodes(InlinedConditionalAnnotation).ToArray();
                if (annotated.FirstOrDefault() is { } ann) return ann;
                return rewritten;
            }

            var targetExpression = (ExpressionSyntax)(Visit(node.Expression) ?? node.Expression);
            if (rewriteSupport == NullConditionalRewrite.Rewrite &&
                !CanSafelyRepeat(targetExpression))
            {
                _context.UnsafeConditionalReceivers.Add(new UnsafeConditionalReceiverInfo(node.Expression));
            }

            _conditionalAccessExpressionsStack.Push(targetExpression);

            var rewrittenWhenNotNull = (ExpressionSyntax)(Visit(node.WhenNotNull) ?? node.WhenNotNull);
            rewrittenWhenNotNull = CreateMemberAccessFromDotPrefixedExpression(targetExpression, rewrittenWhenNotNull);

            if (rewriteSupport is NullConditionalRewrite.Ignore)
            {
                // Ignore the conditional access and simply return the accessed expression.
                // Nullable-flow diagnostics from that access follow the generated file's
                // project-level nullable warning policy.
                return RestoreNullableValueType(node, rewrittenWhenNotNull);
            }

            if (rewriteSupport is NullConditionalRewrite.Rewrite)
            {
                if (!CanQuerySemanticModel(node))
                {
                    return base.VisitConditionalAccessExpression(node);
                }

                var typeInfo = model.GetTypeInfo(node);
                var convertedType = typeInfo.ConvertedType ?? typeInfo.Type;

                if (convertedType is not null)
                {
                    // A null-conditional access always produces null when its receiver is null.
                    // Its converted type can still be non-nullable when it is immediately consumed
                    // by an expression such as `??`, so explicitly retain that nullability here.
                    var castTypeName = TypeDisplay.ForSymbol(
                        convertedType,
                        NullableAnnotation.Annotated,
                        nullablePolicy);

                    var nullBranch = CastExpression(
                        ParseTypeName(castTypeName),
                        LiteralExpression(SyntaxKind.NullLiteralExpression));

                    return ParenthesizedExpression(
                        ConditionalExpression(
                            BinaryExpression(
                                SyntaxKind.NotEqualsExpression,
                                targetExpression.WithoutTrivia().WithTrailingTrivia(Space),
                                LiteralExpression(SyntaxKind.NullLiteralExpression).WithLeadingTrivia(Space)
                            ),
                            ParenthesizedExpression(rewrittenWhenNotNull.WithoutTrivia())
                                .WithLeadingTrivia(Space)
                                .WithTrailingTrivia(Space),
                            nullBranch.WithLeadingTrivia(Space)
                        )
                    );
                }
            }

            return base.VisitConditionalAccessExpression(node);
        }
        finally
        {
            _conditionalAccessExpressionsStack.Pop();
        }
    }

    /// <summary>
    /// <c>A?.Number</c> is <c>int?</c>, but <c>A.Number</c> is <c>int</c>. Restore the original type where the
    /// surrounding code depends on it, such as <c>??</c> or an inferred type argument.
    /// </summary>
    private ExpressionSyntax RestoreNullableValueType(ConditionalAccessExpressionSyntax node, ExpressionSyntax access)
    {
        if (!CanQuerySemanticModel(node) ||
            model.GetTypeInfo(node).Type is not INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } type ||
            model.GetTypeInfo(node.WhenNotNull).Type is not { } accessType ||
            !SymbolEqualityComparer.Default.Equals(accessType, type.TypeArguments[0]) ||
            AcceptsNonNullableValue(node))
        {
            return access;
        }

        // An adapted source can declare the member with another type, and a cast to the template's type could narrow it.
        if (_context.AdaptedSource is { } adapted &&
            !(TryGetSourcePath(node.WhenNotNull, adapted.Parameter) is { } path &&
              AdaptationValidator.TryResolveReadablePath(adapted.Type, path, out var member) &&
              SymbolEqualityComparer.Default.Equals(AdaptationValidator.GetMemberType(member!), accessType)))
        {
            return access;
        }

        var operand = access.WithoutTrivia();
        return CastExpression(
            ParseTypeName(TypeDisplay.ForSymbol(type, NullableAnnotation.Annotated, nullablePolicy)),
            operand is MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax
                ? operand
                : ParenthesizedExpression(operand));
    }

    /// <summary>
    /// Returns whether the value is used where the compiler converts <c>int</c> to <c>int?</c> itself, or where both
    /// types give the same result.
    /// </summary>
    private bool AcceptsNonNullableValue(ConditionalAccessExpressionSyntax node)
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
                return _context.CallStack.Count == 0;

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
    private IReadOnlyList<string>? TryGetSourcePath(ExpressionSyntax expression, IParameterSymbol source)
    {
        switch (expression)
        {
            case IdentifierNameSyntax identifier:
                return SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(identifier).Symbol, source) ? [] : null;
            case ParenthesizedExpressionSyntax parenthesized:
                return TryGetSourcePath(parenthesized.Expression, source);
            case ConditionalAccessExpressionSyntax conditional:
                return TryGetSourcePath(conditional.WhenNotNull, source);
            case MemberAccessExpressionSyntax access:
                return Append(TryGetSourcePath(access.Expression, source), access.Name);
            case MemberBindingExpressionSyntax binding:
                var owner = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                    .First(conditional => conditional.WhenNotNull.Span.Contains(binding.Span));
                return Append(TryGetSourcePath(owner.Expression, source), binding.Name);
            default:
                return null;
        }

        static IReadOnlyList<string>? Append(IReadOnlyList<string>? path, SimpleNameSyntax name) =>
            path is null ? null : [.. path, name.Identifier.ValueText];
    }

    private static bool CanSafelyRepeat(ExpressionSyntax expression)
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
    private bool IsRepeatableLinqCall(InvocationExpressionSyntax original, InvocationExpressionSyntax rewritten)
    {
        if (!CanQuerySemanticModel(original) ||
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

    /// <summary>
    /// Reconstructs member/element/Invocation access off a ConditionalAccess target into normal access.
    /// </summary>
    private static ExpressionSyntax CreateMemberAccessFromDotPrefixedExpression(
        ExpressionSyntax targetExpression,
        ExpressionSyntax whenNotNullExpression)
    {
        ExpressionSyntax Transform(ExpressionSyntax expr, ExpressionSyntax currentTarget)
        {
            switch (expr)
            {
                case MemberBindingExpressionSyntax mb:
                    return MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, currentTarget, mb.Name);

                case ElementBindingExpressionSyntax eb:
                    return ElementAccessExpression(currentTarget, eb.ArgumentList);

                case InvocationExpressionSyntax inv:
                    {
                        var newCallee = Transform(inv.Expression, currentTarget);
                        return inv.WithExpression(newCallee);
                    }

                case MemberAccessExpressionSyntax ma:
                    {
                        var left = Transform(ma.Expression, currentTarget);
                        return MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, left, ma.Name);
                    }

                case ElementAccessExpressionSyntax ea:
                    {
                        var left = Transform(ea.Expression, currentTarget);
                        return ElementAccessExpression(left, ea.ArgumentList);
                    }

                default:
                    return expr;
            }
        }

        return Transform(whenNotNullExpression, targetExpression);
    }

    public override SyntaxNode? VisitMemberBindingExpression(MemberBindingExpressionSyntax node)
    {
        if (rewriteSupport == NullConditionalRewrite.None || _conditionalAccessExpressionsStack.Count == 0)
        {
            return base.VisitMemberBindingExpression(node);
        }

        var targetExpression = _conditionalAccessExpressionsStack.Peek();
        if (CanQuerySemanticModel(node) && model.GetSymbolInfo(node).Symbol is IPropertySymbol property && RoslynCompatibility.IsExtensionType(property.ContainingType))
            return RewriteExtensionProperty(node, property, targetExpression, receiverAlreadyVisited: true);
        var memberAccess = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, targetExpression, node.Name);
        return memberAccess.WithTriviaFrom(node);
    }

    public override SyntaxNode? VisitElementBindingExpression(ElementBindingExpressionSyntax node)
    {
        if (rewriteSupport == NullConditionalRewrite.None || _conditionalAccessExpressionsStack.Count == 0)
        {
            return base.VisitElementBindingExpression(node);
        }

        var targetExpression = _conditionalAccessExpressionsStack.Peek();
        // The index arguments still belong to the original bound syntax tree.
        // Visit them before rebuilding the element access, so arguments referring
        // to parameters of an inlined helper receive symbol-aware substitutions.
        var rewrittenArguments = (BracketedArgumentListSyntax)Visit(node.ArgumentList)!;
        return ElementAccessExpression(targetExpression, rewrittenArguments);
    }

    // Binary expressions are handled in the CollectionExpressionRewriter partial to avoid duplication.
}
#nullable restore
