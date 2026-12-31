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
    // The receivers that replace member bindings. A null entry keeps the bindings of a preserved operator.
    private readonly Stack<ExpressionSyntax?> _conditionalAccessExpressionsStack = new();

    /// <summary>The kind of code around the current node: a method body can contain expression trees.</summary>
    private GenerationTarget CurrentTarget =>
        options.Target == GenerationTarget.Method && _context.ExpressionLambdaDepth > 0
            ? GenerationTarget.Expression
            : options.Target;

    public override SyntaxNode? VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
    {
        var canQueryModel = CanQuerySemanticModel(node);
        var receiverType = canQueryModel ? GetActualType(node.Expression) : null;
        var requiresExpansion = canQueryModel && !NullConditionalAnalyzer.IsNeverNull(receiverType) && CallsInaccessibleHelper(node);
        if (options.NullPolicy == NullConditionalRewrite.None && !NullConditionalAnalyzer.IsNeverNull(receiverType) && !requiresExpansion)
        {
            return VisitUnsupportedConditionalAccess(node);
        }

        if (!canQueryModel)
        {
            return base.VisitConditionalAccessExpression(node);
        }

        var lowering = requiresExpansion
            ? NullConditionalLowering.NullCheck
            : NullConditionalAnalyzer.IsNeverNullSequence(node.Expression, model)
                ? NullConditionalLowering.Remove
                : NullConditionalAnalyzer.ChooseLowering(node, receiverType, model, catalog, options, CurrentTarget);
        var receiver = (ExpressionSyntax)Visit(node.Expression)!;
        if (lowering == NullConditionalLowering.Preserve)
        {
            return node.WithExpression(receiver).WithWhenNotNull(VisitWhenNotNull(node, null));
        }

        if (lowering == NullConditionalLowering.NullCheck && !NullConditionalAnalyzer.CanSafelyRepeat(receiver))
        {
            if (requiresExpansion || CurrentTarget == GenerationTarget.Method && options.NullPolicy == NullConditionalRewrite.Auto)
            {
                // An ordinary method can keep the receiver in a variable instead of repeating it.
                var variable = Identifier("__amReceiver" + _context.ReceiverVariableCount++);
                return CreateConditional(node,
                    IsPatternExpression(receiver.WithoutTrivia().WithTrailingTrivia(Space),
                        RecursivePattern()
                            .WithPropertyPatternClause(PropertyPatternClause())
                            .WithDesignation(SingleVariableDesignation(variable).WithLeadingTrivia(Space))
                            .WithLeadingTrivia(Space)),
                    VisitWhenNotNull(node, IdentifierName(variable)));
            }

            _context.UnsafeConditionalReceivers.Add(new UnsafeConditionalReceiverInfo(node.Expression));
        }

        var checkedReceiver = lowering == NullConditionalLowering.NullCheck && options.NullablePolicy.WarningsEnabled &&
                              !IsNullForgiving(receiver) && !NullConditionalAnalyzer.HasTrackedNullState(receiver)
            ? PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, receiver.WithoutTrailingTrivia())
                .WithTrailingTrivia(receiver.GetTrailingTrivia())
            : receiver;
        var value = NullConditionalAnalyzer.IsNullableValueType(receiverType)
            ? MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, checkedReceiver.WithoutTrivia(), IdentifierName("Value"))
            : checkedReceiver;
        var access = VisitWhenNotNull(node, value);
        if (lowering == NullConditionalLowering.Remove)
        {
            // Nullable-flow diagnostics from the access follow the generated file's
            // project-level nullable warning policy.
            return RestoreNullableValueType(node, access);
        }

        if (CurrentTarget == GenerationTarget.Expression)
        {
            access = PreserveNullCheckOfProperty(node, access);
        }

        return CreateConditional(node,
            BinaryExpression(
                SyntaxKind.NotEqualsExpression,
                receiver.WithoutTrivia().WithTrailingTrivia(Space),
                LiteralExpression(SyntaxKind.NullLiteralExpression).WithLeadingTrivia(Space)),
            access);
    }

    private ExpressionSyntax VisitUnsupportedConditionalAccess(ConditionalAccessExpressionSyntax node)
    {
        if (options.Target != GenerationTarget.Update)
        {
            _context.UnsupportedNullConditionals.Add(new UnsupportedNullConditionalInfo(node));
        }

        return node.WithExpression((ExpressionSyntax)Visit(node.Expression)!).WithWhenNotNull(VisitWhenNotNull(node, null));
    }

    /// <summary>
    /// Returns whether a helper is called after <c>?.</c> in an update method, but only its own class can call it. The
    /// operator cannot be preserved then, because the body of the helper has to replace the call.
    /// </summary>
    private bool CallsInaccessibleHelper(ConditionalAccessExpressionSyntax node) =>
        options is { Target: GenerationTarget.Update, NullPolicy: NullConditionalRewrite.None } && _context.CallStack.Count > 0 &&
        node.WhenNotNull.DescendantNodesAndSelf(static child => child is not BaseArgumentListSyntax).Any(child =>
            child is MemberBindingExpressionSyntax or MemberAccessExpressionSyntax &&
            model.GetSymbolInfo(child).Symbol is { } member && !IsAccessibleFromOutput(member) &&
            (member is IMethodSymbol method
                ? catalog.TryGetValue(method, out _)
                : member is IPropertySymbol property && RoslynCompatibility.IsExtensionType(property.ContainingType) &&
                  catalog.TryGetProperty(property, out _)));

    /// <summary>
    /// Returns whether the call is an operand of a <c>?.</c> that <see cref="NullConditionalRewrite.None"/> preserves. A
    /// call that is not possible in the generated code is always replaced with the body of the helper.
    /// </summary>
    private bool IsAfterPreservedOperator(InvocationExpressionSyntax node, IMethodSymbol method) =>
        options.NullPolicy == NullConditionalRewrite.None &&
        IsAccessibleFromOutput(method) &&
        node.Parent is ConditionalAccessExpressionSyntax conditional &&
        !(CanQuerySemanticModel(conditional) && NullConditionalAnalyzer.IsNeverNull(GetActualType(conditional.Expression)));

    /// <summary>Visits the part after <c>?.</c>. Without a receiver, its member bindings are preserved.</summary>
    private ExpressionSyntax VisitWhenNotNull(ConditionalAccessExpressionSyntax node, ExpressionSyntax? receiver)
    {
        _conditionalAccessExpressionsStack.Push(receiver);
        try
        {
            var rewritten = (ExpressionSyntax)Visit(node.WhenNotNull)!;
            return receiver is null ? rewritten : CreateMemberAccessFromDotPrefixedExpression(receiver, rewritten);
        }
        finally
        {
            _conditionalAccessExpressionsStack.Pop();
        }
    }

    private ExpressionSyntax CreateConditional(
        ConditionalAccessExpressionSyntax node, ExpressionSyntax condition, ExpressionSyntax whenNotNull)
    {
        // A null-conditional access always produces null when its receiver is null.
        // Its converted type can still be non-nullable when it is immediately consumed
        // by an expression such as `??`, so explicitly retain that nullability here.
        var typeInfo = model.GetTypeInfo(node);
        ExpressionSyntax nullBranch = LiteralExpression(SyntaxKind.NullLiteralExpression);
        if ((typeInfo.ConvertedType ?? typeInfo.Type) is { } convertedType)
        {
            nullBranch = CastExpression(
                ParseTypeName(TypeName(convertedType, NullableAnnotation.Annotated)),
                nullBranch);
        }

        return ParenthesizedExpression(
            ConditionalExpression(
                condition,
                ParenthesizedExpression(whenNotNull.WithoutTrivia())
                    .WithLeadingTrivia(Space)
                    .WithTrailingTrivia(Space),
                nullBranch.WithLeadingTrivia(Space)));
    }

    /// <summary>
    /// EF Core drops the check from <c>A != null ? A.Items.Count : null</c>, because only properties follow the
    /// receiver, and returns 0 for a missing object. <c>A.Date.HasValue</c> has the same problem. Equivalent code that
    /// is not a property keeps the check.
    /// </summary>
    private ExpressionSyntax PreserveNullCheckOfProperty(ConditionalAccessExpressionSyntax node, ExpressionSyntax access)
    {
        if (access.WithoutTrivia() is not MemberAccessExpressionSyntax property)
        {
            return access;
        }

        if (NullConditionalAnalyzer.EndsWithCollectionCount(node.WhenNotNull, GetActualMember(node.WhenNotNull)))
        {
            return InvocationExpression(
                ParseExpression("global::System.Linq.Enumerable.Count"),
                ArgumentList(SingletonSeparatedList(Argument(property.Expression))));
        }

        return NullConditionalAnalyzer.EndsWithHasValue(node.WhenNotNull, model)
            ? BinaryExpression(
                SyntaxKind.NotEqualsExpression,
                property.Expression.WithTrailingTrivia(Space),
                LiteralExpression(SyntaxKind.NullLiteralExpression).WithLeadingTrivia(Space))
            : access;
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
        if (options.AdaptedSource is not null &&
            !(TryGetAdaptedMember(node.WhenNotNull) is { } member &&
              SymbolEqualityComparer.Default.Equals(AdaptationValidator.GetMemberType(member), accessType)))
        {
            return access;
        }

        var operand = access.WithoutTrivia();
        return CastExpression(
            ParseTypeName(TypeName(type, NullableAnnotation.Annotated)),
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
        var member = CanQuerySemanticModel(node) ? model.GetSymbolInfo(node).Symbol : null;
        if (_conditionalAccessExpressionsStack.Count == 0 ||
            _conditionalAccessExpressionsStack.Peek() is not { } targetExpression)
        {
            ReportInaccessible(member);
            return base.VisitMemberBindingExpression(node);
        }

        if (member is IPropertySymbol property && RoslynCompatibility.IsExtensionType(property.ContainingType))
            return RewriteExtensionProperty(node, property, targetExpression, receiverAlreadyVisited: true);
        if (member is IPropertySymbol { IsStatic: false } instanceProperty && ComputedProperty.IsComputed(instanceProperty, model.Compilation) &&
            TryInlineProperty(node, instanceProperty, targetExpression,
                node.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault(conditional => conditional.WhenNotNull.Span.Contains(node.Span)) is { } owner
                    ? model.GetTypeInfo(owner.Expression).Type
                    : null,
                isSource: node.Parent is ConditionalAccessExpressionSyntax access && IsSourcePath(access.Expression)) is { } body)
            return body;
        ReportInaccessible(member);
        var memberAccess = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, targetExpression, node.Name);
        return memberAccess.WithTriviaFrom(node);
    }

    public override SyntaxNode? VisitElementBindingExpression(ElementBindingExpressionSyntax node)
    {
        if (_conditionalAccessExpressionsStack.Count == 0 ||
            _conditionalAccessExpressionsStack.Peek() is not { } targetExpression)
        {
            return base.VisitElementBindingExpression(node);
        }

        // The index arguments still belong to the original bound syntax tree.
        // Visit them before rebuilding the element access, so arguments referring
        // to parameters of an inlined helper receive symbol-aware substitutions.
        var rewrittenArguments = (BracketedArgumentListSyntax)Visit(node.ArgumentList)!;
        return ElementAccessExpression(targetExpression, rewrittenArguments);
    }

    // Binary expressions are handled in the CollectionExpressionRewriter partial to avoid duplication.
}
#nullable restore
