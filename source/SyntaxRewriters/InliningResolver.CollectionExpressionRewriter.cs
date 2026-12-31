#nullable enable
using System.Collections.Generic;
using System.Linq;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Rewrites collection expressions (<c>[]</c>, <c>[a, b]</c>, <c>[.. source, c]</c>) into explicit
/// array/list creations and <see cref="System.Linq.Enumerable"/> calls. Collection expressions are not
/// allowed in expression trees (CS9175), while the rewritten forms are, and EF Core translates them.
/// </summary>
internal sealed partial class InliningResolver
{
    private const string EnumerableTypeName = "global::System.Linq.Enumerable";
    private const string SpreadElementParameterName = "__alephElement";

    private enum CollectionTargetKind
    {
        Array,
        List,
        Other
    }

    public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node)
    {
        if (RewriteNullTestOfTypeParameter(node) is { } nullTest)
        {
            return nullTest;
        }

        if (options.Target != GenerationTarget.Update && TryLowerIsConstant(node, out var comparison))
        {
            return comparison;
        }

        if (!node.OperatorToken.IsKind(SyntaxKind.QuestionQuestionToken))
        {
            var rewritten = (BinaryExpressionSyntax?)base.VisitBinaryExpression(node);
            return node.IsKind(SyntaxKind.AsExpression) && rewritten != null
                ? rewritten.WithRight(GetFullyQualifiedTypeSyntax((TypeSyntax)node.Right, (TypeSyntax)rewritten.Right, allowNullable: false))
                : rewritten;
        }

        // Visit both sides to apply nested rewrites (including collection expressions) while preserving '??'.
        var leftVisited = (ExpressionSyntax)(Visit(node.Left) ?? node.Left);
        var rightVisited = (ExpressionSyntax)(Visit(node.Right) ?? node.Right);

        return BinaryExpression(
                SyntaxKind.CoalesceExpression,
                leftVisited.WithoutTrivia(),
                Token(SyntaxKind.QuestionQuestionToken).WithTrailingTrivia(Space).WithLeadingTrivia(Space),
                rightVisited.WithoutTrivia())
            .WithTriviaFrom(node);
    }

    public override SyntaxNode? VisitCollectionExpression(CollectionExpressionSyntax node)
    {
        if (!CanQuerySemanticModel(node) ||
            model.GetTypeInfo(node).ConvertedType is not { TypeKind: not TypeKind.Error } targetType ||
            !TryGetCollectionTarget(targetType, out var kind, out var elementType))
        {
            return KeepCollectionExpression(node);
        }

        if (node.Elements.Count == 0)
            return CreateEmptyCollection(targetType, kind, elementType).WithTriviaFrom(node);

        // Consecutive plain elements are grouped; every spread becomes its own segment.
        var segments = new List<(List<ExpressionSyntax>? Items, ExpressionSyntax? Spread)>();
        var needsTypeArguments = false;
        foreach (var element in node.Elements)
        {
            switch (element)
            {
                case ExpressionElementSyntax expressionElement:
                    var item = VisitExpression(expressionElement.Expression);
                    if (segments.Count > 0 && segments[segments.Count - 1].Items is { } items)
                        items.Add(item);
                    else
                        segments.Add((new List<ExpressionSyntax> { item }, null));
                    break;
                case SpreadElementSyntax spreadElement:
                    if (!TryRewriteSpread(spreadElement, elementType, out var spread, out var covariant))
                        return KeepCollectionExpression(node);
                    needsTypeArguments |= covariant;
                    segments.Add((null, spread));
                    break;
                default:
                    // Element kinds added by newer language versions are left for the compiler to report.
                    return KeepCollectionExpression(node);
            }
        }

        if (segments.Count == 1 && segments[0].Items is { } onlyItems)
        {
            var initializer = CreateCollectionInitializer(SyntaxKind.CollectionInitializerExpression, onlyItems);
            ExpressionSyntax? created = kind switch
            {
                CollectionTargetKind.Array => CreateArray(elementType, onlyItems),
                CollectionTargetKind.List => ObjectCreationExpression(ListTypeSyntax(elementType), null, initializer),
                _ => HasParameterlessConstructor(targetType) && HasAddMethod(targetType)
                    ? ObjectCreationExpression(TargetTypeSyntax(targetType), null, initializer)
                    : CreateFromSequence(targetType, CreateArray(elementType, onlyItems)),
            };
            return created?.WithTriviaFrom(node) ?? KeepCollectionExpression(node);
        }

        // Explicit type arguments are only needed when a covariant spread would infer another element type.
        var typeArgument = needsTypeArguments ? elementType : null;
        var sequence = segments
            .Select(segment => segment.Spread ?? CreateArray(elementType, segment.Items!))
            .Aggregate((left, right) => EnumerableCall("Concat", typeArgument, left, right));

        var result = kind switch
        {
            CollectionTargetKind.Array => EnumerableCall("ToArray", typeArgument, sequence),
            CollectionTargetKind.List => EnumerableCall("ToList", typeArgument, sequence),
            _ => CreateFromSequence(targetType, sequence),
        };
        return result?.WithTriviaFrom(node) ?? KeepCollectionExpression(node);
    }

    /// <summary>Leaves a collection expression as it is, which only an ordinary method allows.</summary>
    private SyntaxNode? KeepCollectionExpression(CollectionExpressionSyntax node)
    {
        if (options.Target == GenerationTarget.Expression && CanQuerySemanticModel(node) &&
            model.GetTypeInfo(node).ConvertedType is { TypeKind: not TypeKind.Error } type)
            _context.UnsupportedSyntax.Add((node.GetLocation(),
                $"a collection expression of type '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'"));
        return base.VisitCollectionExpression(node);
    }

    private ExpressionSyntax VisitExpression(ExpressionSyntax expression) =>
        ((ExpressionSyntax)(Visit(expression) ?? expression)).WithoutTrivia();

    private bool TryRewriteSpread(SpreadElementSyntax spread, ITypeSymbol elementType, out ExpressionSyntax rewritten, out bool covariant)
    {
        rewritten = null!;
        covariant = false;
        var sourceType = model.GetTypeInfo(spread.Expression).Type;
        if (sourceType is null || !TryGetEnumerableElementType(sourceType, out var sourceElementType))
            return false;

        rewritten = VisitExpression(spread.Expression);
        var conversion = model.Compilation.ClassifyConversion(sourceElementType, elementType);
        if (conversion.IsIdentity)
            return true;

        if (conversion.IsImplicit && conversion.IsReference)
        {
            covariant = true; // IEnumerable<T> is covariant; explicit type arguments pick the target element type.
            return true;
        }

        // Boxing, numeric, nullable and user-defined conversions need an explicit per-element cast.
        var parameter = IdentifierName(SpreadElementParameterName);
        var cast = SimpleLambdaExpression(
                Parameter(Identifier(SpreadElementParameterName)),
                CastExpression(ElementTypeSyntax(elementType), parameter))
            .WithArrowToken(Token(SyntaxKind.EqualsGreaterThanToken).WithLeadingTrivia(Space).WithTrailingTrivia(Space));
        rewritten = InvocationExpression(
            ParseExpression($"{EnumerableTypeName}.Select"),
            CreateArgumentList(rewritten, cast));
        return true;
    }

    private bool TryGetCollectionTarget(ITypeSymbol targetType, out CollectionTargetKind kind, out ITypeSymbol elementType)
    {
        kind = CollectionTargetKind.Other;
        elementType = null!;

        if (targetType is IArrayTypeSymbol { Rank: 1 } arrayType)
        {
            kind = CollectionTargetKind.Array;
            elementType = arrayType.ElementType;
            return true;
        }

        if (targetType is not INamedTypeSymbol namedType || !TryGetEnumerableElementType(namedType, out elementType))
            return false;

        if (CollectionHelper.IsListType(namedType))
        {
            kind = CollectionTargetKind.List;
            return true;
        }

        if (namedType.TypeKind == TypeKind.Interface)
        {
            // Mirrors the compiler: mutable interfaces get a List<T>, read-only ones an array.
            kind = IsGenericCollectionInterface(namedType, "ICollection", "IList")
                ? CollectionTargetKind.List
                : IsGenericCollectionInterface(namedType, "IEnumerable", "IReadOnlyCollection", "IReadOnlyList")
                    ? CollectionTargetKind.Array
                    : CollectionTargetKind.Other;
            return kind != CollectionTargetKind.Other;
        }

        return namedType.TypeKind is TypeKind.Class or TypeKind.Struct;
    }

    private static bool IsGenericCollectionInterface(INamedTypeSymbol type, params string[] names) =>
        type.IsGenericType &&
        type.OriginalDefinition.ContainingNamespace?.ToDisplayString() == "System.Collections.Generic" &&
        names.Contains(type.OriginalDefinition.Name);

    private static bool TryGetEnumerableElementType(ITypeSymbol type, out ITypeSymbol elementType)
    {
        if (type is IArrayTypeSymbol arrayType)
        {
            elementType = arrayType.ElementType;
            return true;
        }

        var enumerable = type is INamedTypeSymbol named && IsGenericCollectionInterface(named, "IEnumerable")
            ? named
            : type.AllInterfaces.FirstOrDefault(i => IsGenericCollectionInterface(i, "IEnumerable"));
        elementType = enumerable?.TypeArguments[0]!;
        return enumerable is not null;
    }

    private static bool HasParameterlessConstructor(ITypeSymbol type) =>
        type.IsValueType ||
        type is INamedTypeSymbol { IsAbstract: false } named &&
        named.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);

    private static bool HasAddMethod(ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers("Add").OfType<IMethodSymbol>().Any(m =>
                    !m.IsStatic && m.Parameters.Length == 1 && m.DeclaredAccessibility == Accessibility.Public))
                return true;
        }

        return false;
    }

    private ExpressionSyntax? CreateFromSequence(ITypeSymbol targetType, ExpressionSyntax sequence)
    {
        if (targetType is not INamedTypeSymbol { IsAbstract: false } named ||
            !named.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public &&
                c.Parameters.Length == 1 &&
                TryGetEnumerableElementType(c.Parameters[0].Type, out _)))
        {
            return null;
        }

        return ObjectCreationExpression(TargetTypeSyntax(targetType))
            .WithArgumentList(CreateArgumentList(sequence));
    }

    private ExpressionSyntax CreateEmptyCollection(ITypeSymbol targetType, CollectionTargetKind kind, ITypeSymbol elementType) =>
        kind switch
        {
            CollectionTargetKind.Array when targetType is IArrayTypeSymbol =>
                ParseExpression($"global::System.Array.Empty<{ElementTypeName(elementType)}>()"),
            CollectionTargetKind.Array or CollectionTargetKind.List =>
                ObjectCreationExpression(ListTypeSyntax(elementType)).WithArgumentList(ArgumentList()),
            _ => ObjectCreationExpression(TargetTypeSyntax(targetType)).WithArgumentList(ArgumentList()),
        };

    private ExpressionSyntax CreateArray(ITypeSymbol elementType, IEnumerable<ExpressionSyntax> items) =>
        ArrayCreationExpression(
            ArrayType(ElementTypeSyntax(elementType).WithLeadingTrivia(Space), SingletonList(ArrayRankSpecifier())),
            CreateCollectionInitializer(SyntaxKind.ArrayInitializerExpression, items));

    private static InitializerExpressionSyntax CreateCollectionInitializer(SyntaxKind kind, IEnumerable<ExpressionSyntax> items) =>
        InitializerExpression(
            kind,
            Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(Space).WithTrailingTrivia(Space),
            CreateSeparatedList(items),
            Token(SyntaxKind.CloseBraceToken).WithLeadingTrivia(Space));

    private static SeparatedSyntaxList<T> CreateSeparatedList<T>(IEnumerable<T> nodes) where T : SyntaxNode
    {
        var list = nodes.ToList();
        return SeparatedList(list, Enumerable.Repeat(Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space), list.Count - 1));
    }

    private static ArgumentListSyntax CreateArgumentList(params ExpressionSyntax[] arguments) =>
        ArgumentList(CreateSeparatedList(arguments.Select(Argument)));

    private ExpressionSyntax EnumerableCall(string method, ITypeSymbol? typeArgument, params ExpressionSyntax[] arguments) =>
        InvocationExpression(
            ParseExpression(typeArgument is null
                ? $"{EnumerableTypeName}.{method}"
                : $"{EnumerableTypeName}.{method}<{ElementTypeName(typeArgument)}>"),
            CreateArgumentList(arguments));

    private string ElementTypeName(ITypeSymbol elementType) =>
        TypeName(elementType);

    private TypeSyntax ElementTypeSyntax(ITypeSymbol elementType) => ParseTypeName(ElementTypeName(elementType));

    private TypeSyntax ListTypeSyntax(ITypeSymbol elementType) =>
        ParseTypeName($"global::System.Collections.Generic.List<{ElementTypeName(elementType)}>").WithLeadingTrivia(Space);

    private TypeSyntax TargetTypeSyntax(ITypeSymbol targetType) =>
        ParseTypeName(TypeName(targetType, NullableAnnotation.NotAnnotated)).WithLeadingTrivia(Space);
}

#nullable restore
