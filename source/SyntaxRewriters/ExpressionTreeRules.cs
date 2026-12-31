#nullable enable

using System.Collections.Immutable;
using System.Linq;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Finds C# that is valid in a method, but that the compiler rejects in an expression tree. Without this check the
/// error would appear in the generated file. Syntax that AlephMapper rewrites, such as patterns, is not included.
/// </summary>
internal static class ExpressionTreeRules
{
    // ArgumentKind.ParamCollection, which Roslyn 4.8 does not declare.
    private const int ParamCollection = 4;

    /// <summary>Returns a description of the unsupported syntax for a diagnostic message, or null.</summary>
    public static string? FindProblem(ExpressionSyntax node, SemanticModel model) =>
        FindSyntaxProblem(node) ?? FindSemanticProblem(node, model);

    private static string? FindSyntaxProblem(ExpressionSyntax node) => node switch
    {
        WithExpressionSyntax => "a 'with' expression",
        RangeExpressionSyntax => "a range",
        PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.IndexExpression) => "an index from the end",
        PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) ||
                                                prefix.IsKind(SyntaxKind.PreDecrementExpression) => "an assignment",
        PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) ||
                                                  postfix.IsKind(SyntaxKind.PostDecrementExpression) => "an assignment",
        AssignmentExpressionSyntax { Left: ImplicitElementAccessSyntax } =>
            "an indexer initializer like '[key] = value'; use '{ key, value }'",
        AssignmentExpressionSyntax { Parent: not InitializerExpressionSyntax } => "an assignment",
        DeclarationExpressionSyntax => "an 'out' variable",
        IdentifierNameSyntax { Identifier.ValueText: "_", Parent: ArgumentSyntax argument }
            when argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) => "an 'out' variable",
        TupleExpressionSyntax => "a tuple",
        AnonymousMethodExpressionSyntax => "an anonymous method",
        LambdaExpressionSyntax { AsyncKeyword.RawKind: not 0 } => "an async lambda",
        LambdaExpressionSyntax { Body: BlockSyntax } => "a lambda with a block body",
        LambdaExpressionSyntax { AttributeLists.Count: > 0 } => "a lambda with attributes",
        ParenthesizedLambdaExpressionSyntax lambda when lambda.ParameterList.Parameters.Any(HasRefModifier) =>
            "a lambda with 'ref', 'in' or 'out' parameters",
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.UnsignedRightShiftExpression) => "the '>>>' operator",
        StackAllocArrayCreationExpressionSyntax or ImplicitStackAllocArrayCreationExpressionSyntax => "'stackalloc'",
        ArrayCreationExpressionSyntax { Initializer: not null } array when array.Type.RankSpecifiers[0].Rank > 1 =>
            "a multidimensional array initializer",
        ImplicitArrayCreationExpressionSyntax { Commas.Count: > 0 } => "a multidimensional array initializer",
        _ => null
    };

    private static bool HasRefModifier(ParameterSyntax parameter) => parameter.Modifiers.Any(modifier =>
        modifier.IsKind(SyntaxKind.RefKeyword) || modifier.IsKind(SyntaxKind.OutKeyword) || modifier.IsKind(SyntaxKind.InKeyword));

    private static string? FindSemanticProblem(ExpressionSyntax node, SemanticModel model)
    {
        // The type of a conversion is not checked: the compiler allows an implicit conversion of an array to a span.
        var type = model.GetTypeInfo(node).Type;
        if (node is not (TypeSyntax and not SimpleNameSyntax) &&
            type is { IsRefLikeType: true } refLike && !IsTypeName(node, model) &&
            !IsReceiverOfInstanceMethod(node, model))
            return $"a value of the ref struct '{refLike.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";

        if (type is { IsTupleType: true } && model.GetConversion(node).IsTupleConversion)
            return "a conversion between tuple types";

        switch (node)
        {
            case ElementAccessExpressionSyntax access when UsesPatternIndexer(access, model):
                return "an index or a range";
            case InitializerExpressionSyntax initializer when CallsExtensionAdd(initializer, model):
            // The rewriter does not visit the initializer of 'new() { ... }' separately.
            case BaseObjectCreationExpressionSyntax { Initializer: { } created } when CallsExtensionAdd(created, model):
                return "a collection initializer that calls an extension 'Add' method";
            case SimpleNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax:
                if (FindMemberProblem(model.GetSymbolInfo(node).Symbol) is { } memberProblem) return memberProblem;
                break;
            case CastExpressionSyntax cast:
                return IsDynamic(cast.Expression, model) && !IsObject(model.GetTypeInfo(cast).Type) ? Dynamic : null;
            case BinaryExpressionSyntax binary when !binary.IsKind(SyntaxKind.IsExpression) && !binary.IsKind(SyntaxKind.AsExpression) &&
                                                   !binary.IsKind(SyntaxKind.CoalesceExpression):
                return IsDynamic(binary.Left, model) || IsDynamic(binary.Right, model) ? Dynamic : null;
        }

        return node switch
        {
            InvocationExpressionSyntax or ElementAccessExpressionSyntax or MemberAccessExpressionSyntax
                when model.GetOperation(node) is IDynamicInvocationOperation or IDynamicMemberReferenceOperation or
                    IDynamicIndexerAccessOperation => Dynamic,
            BaseObjectCreationExpressionSyntax when model.GetOperation(node) is IDynamicObjectCreationOperation => Dynamic,
            InvocationExpressionSyntax when model.GetOperation(node) is IInvocationOperation call => FindArgumentProblem(call.Arguments),
            BaseObjectCreationExpressionSyntax when model.GetOperation(node) is IObjectCreationOperation creation =>
                FindArgumentProblem(creation.Arguments),
            _ => null
        };
    }

    private const string Dynamic = "a 'dynamic' operation";

    /// <summary>Whether <c>System.Index</c> or <c>System.Range</c> is used with a type that has no indexer for it.</summary>
    private static bool UsesPatternIndexer(ElementAccessExpressionSyntax access, SemanticModel model) =>
        access.ArgumentList.Arguments.Count == 1 &&
        IsIndexOrRange(model.GetTypeInfo(access.ArgumentList.Arguments[0].Expression).Type) &&
        !(model.GetSymbolInfo(access).Symbol is IPropertySymbol { Parameters.Length: 1 } indexer && IsIndexOrRange(indexer.Parameters[0].Type));

    private static bool IsIndexOrRange(ITypeSymbol? type) => type is
        { Name: "Index" or "Range", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    private static bool CallsExtensionAdd(InitializerExpressionSyntax initializer, SemanticModel model) =>
        initializer.IsKind(SyntaxKind.CollectionInitializerExpression) &&
        initializer.Expressions.Any(element => IsExtension(model.GetCollectionInitializerSymbolInfo(element).Symbol));

    private static bool IsExtension(ISymbol? symbol) =>
        symbol is IMethodSymbol method && (method.IsExtensionMethod || RoslynCompatibility.IsExtensionType(method.ContainingType));

    // The compiler accepts this use of a ref struct.
    private static bool IsReceiverOfInstanceMethod(ExpressionSyntax node, SemanticModel model) =>
        node.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access && access.Expression == node &&
        call.Expression == access && model.GetSymbolInfo(call).Symbol is IMethodSymbol method && !IsExtension(method);

    private static bool IsTypeName(ExpressionSyntax node, SemanticModel model) =>
        node is SimpleNameSyntax or MemberAccessExpressionSyntax && model.GetSymbolInfo(node).Symbol is INamespaceOrTypeSymbol;

    private static bool IsDynamic(ExpressionSyntax node, SemanticModel model) =>
        model.GetTypeInfo(node).Type?.TypeKind == TypeKind.Dynamic;

    private static bool IsObject(ITypeSymbol? type) => type is { TypeKind: TypeKind.Dynamic } or { SpecialType: SpecialType.System_Object };

    private static string? FindMemberProblem(ISymbol? symbol) => symbol switch
    {
        IMethodSymbol { ReturnsByRef: true } or IMethodSymbol { ReturnsByRefReadonly: true } or
            IPropertySymbol { ReturnsByRef: true } or IPropertySymbol { ReturnsByRefReadonly: true } =>
            $"'{symbol.Name}', which returns by reference",
        IMethodSymbol { IsStatic: true, IsAbstract: true } or IPropertySymbol { IsStatic: true, IsAbstract: true } =>
            $"the static abstract member '{symbol.Name}'",
        _ => null
    };

    private static string? FindArgumentProblem(ImmutableArray<IArgumentOperation> arguments) => arguments
        .Select(static argument => argument switch
        {
            { ArgumentKind: (ArgumentKind)ParamCollection } =>
                $"arguments for the 'params' span or collection '{argument.Parameter?.Name}'; pass an array",
            { Value: IInterpolatedStringHandlerCreationOperation or
                IConversionOperation { Operand: IInterpolatedStringHandlerCreationOperation } } => "an interpolated string handler",
            _ => null
        })
        .FirstOrDefault(static problem => problem is not null);
}
