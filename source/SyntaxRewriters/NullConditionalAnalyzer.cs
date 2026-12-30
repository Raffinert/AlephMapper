#nullable enable

using AlephMapper.Adaptation;
using AlephMapper.Generation;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.SyntaxRewriters;

/// <summary>The code that replaces a null-conditional operator.</summary>
internal enum NullConditionalLowering
{
    /// <summary>Keeps <c>A?.B</c>.</summary>
    Preserve,

    /// <summary>Generates <c>A.B</c>.</summary>
    Remove,

    /// <summary>Generates <c>A != null ? A.B : null</c>.</summary>
    NullCheck
}

/// <summary>Answers the questions that decide how a null-conditional operator is generated.</summary>
internal static class NullConditionalAnalyzer
{
    public const string RepeatableCallAnnotation = "AlephMapper.RepeatableCall";

    public static NullConditionalLowering ChooseLowering(
        ConditionalAccessExpressionSyntax node,
        ITypeSymbol? receiverType,
        SemanticModel model,
        MappingCatalog catalog,
        InliningOptions options,
        GenerationTarget target)
    {
        if (options.NullPolicy == NullConditionalRewrite.Ignore || IsNeverNull(receiverType))
        {
            return NullConditionalLowering.Remove;
        }

        if (options.NullPolicy == NullConditionalRewrite.Rewrite)
        {
            return NullConditionalLowering.NullCheck;
        }

        if (target == GenerationTarget.Method)
        {
            // The body of an inlined helper is not a member of the receiver and cannot follow ?. directly.
            return IsInlined(node.WhenNotNull, model, catalog)
                ? NullConditionalLowering.NullCheck
                : NullConditionalLowering.Preserve;
        }

        return options.IsPredicate && IsMemberPath(node.WhenNotNull, model)
            ? NullConditionalLowering.Remove
            : NullConditionalLowering.NullCheck;
    }

    /// <summary>Returns the type of the receiver, taking the adapted source into account.</summary>
    public static ITypeSymbol? GetReceiverType(
        ConditionalAccessExpressionSyntax node, SemanticModel model, InliningOptions options)
    {
        if (options.AdaptedSource is { } adapted &&
            TryGetSourcePath(node.Expression, adapted.Parameter, model) is { } path)
        {
            if (path.Count == 0)
            {
                return adapted.Type;
            }

            if (AdaptationValidator.TryResolveReadablePath(adapted.Type, path, out var member))
            {
                return AdaptationValidator.GetMemberType(member!);
            }
        }

        return model.GetTypeInfo(node.Expression).Type;
    }

    /// <summary>
    /// Returns whether <c>?.</c> cannot be applied to the type. An adapted source can use a struct where the template
    /// has a class.
    /// </summary>
    public static bool IsNeverNull(ITypeSymbol? type) => type is { IsValueType: true } && !IsNullableValueType(type);

    public static bool IsNullableValueType(ITypeSymbol? type) =>
        type?.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;

    public static bool IsExpressionTree(ITypeSymbol? type) =>
        type is INamedTypeSymbol { Name: "Expression", IsGenericType: true } &&
        type.ContainingNamespace.ToDisplayString() == "System.Linq.Expressions";

    /// <summary>
    /// Returns whether the value is <c>ICollection&lt;T&gt;.Count</c> or <c>IReadOnlyCollection&lt;T&gt;.Count</c>, so
    /// it is the number of items in the sequence. Another <c>Count</c> can have a different meaning, such as the total
    /// number of items in a page.
    /// </summary>
    public static bool EndsWithCollectionCount(ExpressionSyntax whenNotNull, SemanticModel model, InliningOptions options)
    {
        if (whenNotNull is not (MemberBindingExpressionSyntax or MemberAccessExpressionSyntax))
        {
            return false;
        }

        // The adapted source can declare the collection with another type.
        var symbol = options.AdaptedSource is { } adapted &&
                     TryGetSourcePath(whenNotNull, adapted.Parameter, model) is { Count: > 0 } path &&
                     AdaptationValidator.TryResolveReadablePath(adapted.Type, path, out var member)
            ? member
            : model.GetSymbolInfo(whenNotNull).Symbol;
        return symbol is IPropertySymbol { Name: "Count" } property && IsCollectionCount(property);
    }

    private static bool IsCollectionCount(IPropertySymbol property)
    {
        // The interface can be implemented by the base class whose property is overridden.
        if (property.OverriddenProperty is { } overridden && IsCollectionCount(overridden))
        {
            return true;
        }

        var type = property.ContainingType;
        var interfaces = type.AllInterfaces.Concat([type]).ToArray();
        // With several item types, the compiler could not choose the overload of Enumerable.Count.
        return interfaces.Count(@interface => @interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) == 1 &&
            interfaces
                .Where(@interface => @interface.OriginalDefinition.SpecialType is
                    SpecialType.System_Collections_Generic_ICollection_T or
                    SpecialType.System_Collections_Generic_IReadOnlyCollection_T)
                .SelectMany(@interface => @interface.GetMembers("Count"))
                .Any(count => SymbolEqualityComparer.Default.Equals(count, property) ||
                              SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(count), property));
    }

    public static bool EndsWithHasValue(ExpressionSyntax whenNotNull, SemanticModel model) =>
        whenNotNull is MemberBindingExpressionSyntax or MemberAccessExpressionSyntax &&
        IsHasValue(model.GetSymbolInfo(whenNotNull).Symbol);

    private static bool IsHasValue(ISymbol? symbol) =>
        symbol is IPropertySymbol { Name: "HasValue" } && IsNullableValueType(symbol.ContainingType);

    /// <summary>
    /// Returns whether the value is read only through stored members. SQL returns NULL for them when the receiver is
    /// missing, like <c>?.</c>. Other values, such as <c>Items.Count</c>, <c>Items.Any()</c> or <c>Date.HasValue</c>,
    /// are not NULL for a missing receiver.
    /// </summary>
    private static bool IsMemberPath(ExpressionSyntax expression, SemanticModel model)
    {
        return expression switch
        {
            MemberBindingExpressionSyntax => IsStoredMember(),
            MemberAccessExpressionSyntax access => IsStoredMember() && IsMemberPath(access.Expression, model),
            ConditionalAccessExpressionSyntax conditional =>
                IsMemberPath(conditional.Expression, model) && IsMemberPath(conditional.WhenNotNull, model),
            ParenthesizedExpressionSyntax parenthesized => IsMemberPath(parenthesized.Expression, model),
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) =>
                IsMemberPath(postfix.Operand, model),
            _ => false
        };

        bool IsStoredMember() =>
            model.GetSymbolInfo(expression).Symbol is (IPropertySymbol or IFieldSymbol) and { ContainingType: { } type } member &&
            !RoslynCompatibility.IsExtensionType(type) &&
            !IsHasValue(member) &&
            (type.SpecialType == SpecialType.System_String ||
             !type.AllInterfaces.Any(static @interface => @interface.SpecialType == SpecialType.System_Collections_IEnumerable));
    }

    /// <summary>Returns whether a call or property in the chain after <c>?.</c> is replaced with its body.</summary>
    private static bool IsInlined(ExpressionSyntax whenNotNull, SemanticModel model, MappingCatalog catalog) =>
        whenNotNull.DescendantNodesAndSelf(static node => node is not BaseArgumentListSyntax)
            .Any(node => node is InvocationExpressionSyntax or MemberBindingExpressionSyntax or MemberAccessExpressionSyntax &&
                model.GetSymbolInfo(node).Symbol is { } symbol &&
                (RoslynCompatibility.IsExtensionType(symbol.ContainingType) ||
                 (symbol is IMethodSymbol method && catalog.TryGetValue(method, out _))));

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

    /// <summary>
    /// Returns whether evaluating the rewritten receiver twice gives the same result. Only the nodes that can run
    /// arbitrary code are rejected. This looks at the rewritten code, because a helper is safe once it is inlined.
    /// </summary>
    public static bool CanSafelyRepeat(ExpressionSyntax receiver) =>
        receiver.DescendantNodesAndSelf().All(static node => node switch
        {
            InvocationExpressionSyntax => node.HasAnnotations(RepeatableCallAnnotation),
            BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax or AssignmentExpressionSyntax or
                WithExpressionSyntax or AwaitExpressionSyntax or ThrowExpressionSyntax => false,
            _ => !node.IsKind(SyntaxKind.PreIncrementExpression) && !node.IsKind(SyntaxKind.PreDecrementExpression) &&
                 !node.IsKind(SyntaxKind.PostIncrementExpression) && !node.IsKind(SyntaxKind.PostDecrementExpression)
        });

    private static bool IsPureMethod(IMethodSymbol method) =>
        method.ContainingType is { } type &&
        (type.SpecialType == SpecialType.System_String ||
         type.ToDisplayString() switch
         {
             "System.Math" => true,
             // The order changes with every call.
             "System.Linq.Enumerable" or "System.Linq.Queryable" => method.Name != "Shuffle",
             _ => false
         });

    /// <summary>
    /// Returns whether the call is a LINQ operator or a method of <c>string</c> or <c>Math</c>, which give the same
    /// result when they are repeated. The rewritten tree has no symbols, so the answer is stored in an annotation while the original call is still available.
    /// </summary>
    public static bool IsRepeatableCall(
        InvocationExpressionSyntax original, InvocationExpressionSyntax rewritten, SemanticModel model)
    {
        if (original.SyntaxTree != model.SyntaxTree ||
            model.GetSymbolInfo(original).Symbol is not IMethodSymbol method ||
            !IsPureMethod(method))
        {
            return false;
        }

        // A method group or a delegate variable hides the code it runs, so only lambdas can be checked.
        var arguments = original.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            var isFunction = model.GetTypeInfo(arguments[i].Expression).ConvertedType is { } argumentType &&
                (argumentType.TypeKind == TypeKind.Delegate || IsExpressionTree(argumentType));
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
