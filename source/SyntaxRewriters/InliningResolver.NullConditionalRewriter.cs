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
            if (options.NullPolicy == NullConditionalRewrite.None)
            {
                if (options.Target != GenerationTarget.Update)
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
            if (options.NullPolicy == NullConditionalRewrite.Rewrite &&
                !NullConditionalAnalyzer.CanSafelyRepeat(targetExpression))
            {
                _context.UnsafeConditionalReceivers.Add(new UnsafeConditionalReceiverInfo(node.Expression));
            }

            _conditionalAccessExpressionsStack.Push(targetExpression);

            var rewrittenWhenNotNull = (ExpressionSyntax)(Visit(node.WhenNotNull) ?? node.WhenNotNull);
            rewrittenWhenNotNull = CreateMemberAccessFromDotPrefixedExpression(targetExpression, rewrittenWhenNotNull);

            if (options.NullPolicy is NullConditionalRewrite.Ignore)
            {
                // Ignore the conditional access and simply return the accessed expression.
                // Nullable-flow diagnostics from that access follow the generated file's
                // project-level nullable warning policy.
                return RestoreNullableValueType(node, rewrittenWhenNotNull);
            }

            if (options.NullPolicy is NullConditionalRewrite.Rewrite)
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
                        options.NullablePolicy);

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
            NullConditionalAnalyzer.AcceptsNonNullableValue(node, model, isRootBody: _context.CallStack.Count == 0))
        {
            return access;
        }

        // An adapted source can declare the member with another type, and a cast to the template's type could narrow it.
        if (options.AdaptedSource is { } adapted &&
            !(NullConditionalAnalyzer.TryGetSourcePath(node.WhenNotNull, adapted.Parameter, model) is { } path &&
              AdaptationValidator.TryResolveReadablePath(adapted.Type, path, out var member) &&
              SymbolEqualityComparer.Default.Equals(AdaptationValidator.GetMemberType(member!), accessType)))
        {
            return access;
        }

        var operand = access.WithoutTrivia();
        return CastExpression(
            ParseTypeName(TypeDisplay.ForSymbol(type, NullableAnnotation.Annotated, options.NullablePolicy)),
            operand is MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax
                ? operand
                : ParenthesizedExpression(operand));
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
        if (options.NullPolicy == NullConditionalRewrite.None || _conditionalAccessExpressionsStack.Count == 0)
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
        if (options.NullPolicy == NullConditionalRewrite.None || _conditionalAccessExpressionsStack.Count == 0)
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
