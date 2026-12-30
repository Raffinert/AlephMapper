#nullable enable

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Replaces the type parameters of an inlined generic helper with the type arguments of the call. All type names of the
/// generated code are created here, because the type parameters of a helper do not exist where its body is inserted.
/// </summary>
internal sealed partial class InliningResolver
{
    /// <summary>Returns the name of the type with its own nullable annotation.</summary>
    private string TypeName(ITypeSymbol type)
    {
        var actual = SubstituteForName(type);
        return TypeDisplay.ForSymbol(actual, actual.NullableAnnotation, options.NullablePolicy);
    }

    private string TypeName(ITypeSymbol type, NullableAnnotation annotation) =>
        TypeDisplay.ForSymbol(SubstituteForName(type), annotation, options.NullablePolicy);

    private string QualifiedName(INamespaceOrTypeSymbol symbol) =>
        (symbol is ITypeSymbol type ? SubstituteForName(type) : symbol).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    private ITypeSymbol SubstituteForName(ITypeSymbol type)
    {
        var actual = Substitute(type);
        if (!ReferenceEquals(actual, type) && ContainsUnnamedType(actual)) _context.UnnamedTypeCount++;
        return actual;
    }

    /// <summary>
    /// Finds the actual types of the helper's type parameters. Returns false when the body cannot be used with them, so
    /// the call has to stay as it is.
    /// </summary>
    private bool TryGetTypeArguments(IMethodSymbol invoked, MappingAnalysis mapping,
        out Dictionary<ITypeParameterSymbol, ITypeSymbol>? arguments)
    {
        arguments = null;
        var found = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        if (!AddArguments(mapping.MethodSymbol.TypeParameters, invoked.TypeArguments)) return false;
        for (INamedTypeSymbol? declared = mapping.MethodSymbol.ContainingType, actual = invoked.ContainingType;
             declared is not null && actual is not null;
             declared = declared.ContainingType, actual = actual.ContainingType)
        {
            if (!AddArguments(declared.TypeParameters, actual.TypeArguments)) return false;
        }

        if (found.Count == 0) return true;
        arguments = found;
        return !UsesTypeParameterInUnsupportedWay(mapping, found);

        bool AddArguments(ImmutableArray<ITypeParameterSymbol> parameters, ImmutableArray<ITypeSymbol> values)
        {
            if (parameters.Length != values.Length) return false;
            for (var index = 0; index < parameters.Length; index++)
            {
                var value = Substitute(values[index]);
                if (value.TypeKind == TypeKind.Error) return false;
                if (!SymbolEqualityComparer.Default.Equals(value, parameters[index])) found[parameters[index]] = value;
            }

            return true;
        }
    }

    private static bool UsesTypeParameterInUnsupportedWay(MappingAnalysis mapping, Dictionary<ITypeParameterSymbol, ITypeSymbol> arguments)
    {
        var model = mapping.SemanticModel;
        foreach (var node in mapping.BodyExpression.DescendantNodesAndSelf())
        {
            switch (node)
            {
                // T.Member can be implemented explicitly, and then the actual type has no such member.
                case MemberAccessExpressionSyntax access when model.GetSymbolInfo(access.Expression).Symbol is ITypeParameterSymbol:
                    return true;
                // References are compared here, but the actual type can have its own operator.
                case BinaryExpressionSyntax binary when (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression)) &&
                                                        !binary.Left.IsKind(SyntaxKind.NullLiteralExpression) && !binary.Right.IsKind(SyntaxKind.NullLiteralExpression) &&
                                                        (HasEqualityOperator(binary.Left) || HasEqualityOperator(binary.Right)):
                    return true;
                // A type that is never null cannot be matched with null. Simple null checks are replaced instead.
                case ConstantPatternSyntax pattern when pattern.Expression.IsKind(SyntaxKind.NullLiteralExpression) && !IsSimpleNullCheck(pattern) &&
                                                        model.GetOperation(pattern) is Microsoft.CodeAnalysis.Operations.IPatternOperation
                                                        { InputType: ITypeParameterSymbol input } &&
                                                        arguments.TryGetValue(input, out var argument) && NullConditionalAnalyzer.IsNeverNull(argument):
                    return true;
            }
        }

        return false;

        bool HasEqualityOperator(ExpressionSyntax operand)
        {
            if (model.GetTypeInfo(operand).Type is not ITypeParameterSymbol parameter || !arguments.TryGetValue(parameter, out var type)) return false;
            for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
                if (!current.GetMembers(WellKnownMemberNames.EqualityOperatorName).IsEmpty) return true;
            return false;
        }
    }

    private static bool IsSimpleNullCheck(ConstantPatternSyntax pattern) =>
        pattern.Parent is IsPatternExpressionSyntax or UnaryPatternSyntax { Parent: IsPatternExpressionSyntax };

    /// <summary>
    /// Rewrites <c>x ?? y</c> and null checks of a value whose type parameter became a type that is never null, such as
    /// <c>int</c>. The compiler rejects them for such a type. The value is still evaluated, because reading it can throw.
    /// </summary>
    private ExpressionSyntax? RewriteNullTestOfTypeParameter(ExpressionSyntax node)
    {
        if (typeArguments is null || !CanQuerySemanticModel(node)) return null;
        switch (node)
        {
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression) && IsNeverNullArgument(binary.Left):
                return ParenthesizeCompositeExpression(VisitClean(binary.Left)).WithTriviaFrom(node);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression):
                var value = binary.Right.IsKind(SyntaxKind.NullLiteralExpression) ? binary.Left
                    : binary.Left.IsKind(SyntaxKind.NullLiteralExpression) ? binary.Right : null;
                return value is not null && IsNeverNullArgument(value)
                    ? Compare(value, binary.Kind())
                    : null;
            case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax constant } isNull
                when constant.Expression.IsKind(SyntaxKind.NullLiteralExpression) && IsNeverNullArgument(isNull.Expression):
                return ParenthesizeCompositeExpression(Compare(isNull.Expression, SyntaxKind.EqualsExpression));
            case IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax constant } } isNotNull
                when constant.Expression.IsKind(SyntaxKind.NullLiteralExpression) && IsNeverNullArgument(isNotNull.Expression):
                return ParenthesizeCompositeExpression(Compare(isNotNull.Expression, SyntaxKind.NotEqualsExpression));
            default:
                return null;
        }

        bool IsNeverNullArgument(ExpressionSyntax expression) =>
            model.GetTypeInfo(expression).Type is ITypeParameterSymbol parameter && NullConditionalAnalyzer.IsNeverNull(Substitute(parameter));

        ExpressionSyntax Compare(ExpressionSyntax operand, SyntaxKind comparison)
        {
            var value = VisitClean(operand);
            // Reading a parameter has no effect, so the result is known.
            if (value is IdentifierNameSyntax)
                return LiteralExpression(comparison == SyntaxKind.NotEqualsExpression
                    ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression).WithTriviaFrom(node);
            var boxed = CastExpression(PredefinedType(Token(SyntaxKind.ObjectKeyword)), ParenthesizedExpression(value));
            return PadBinaryOperator(BinaryExpression(comparison, boxed, LiteralExpression(SyntaxKind.NullLiteralExpression)))
                .WithTriviaFrom(node);
        }
    }

    private ITypeSymbol Substitute(ITypeSymbol type)
    {
        if (typeArguments is null) return type;
        switch (type)
        {
            case ITypeParameterSymbol parameter:
                if (!typeArguments.TryGetValue(parameter, out var argument)) return type;
                return type.NullableAnnotation == NullableAnnotation.Annotated && !argument.IsValueType
                    ? argument.WithNullableAnnotation(NullableAnnotation.Annotated)
                    : argument;
            case IArrayTypeSymbol array:
                var element = Substitute(array.ElementType);
                return ReferenceEquals(element, array.ElementType)
                    ? type
                    : model.Compilation.CreateArrayTypeSymbol(element, array.Rank, element.NullableAnnotation)
                        .WithNullableAnnotation(type.NullableAnnotation);
            case INamedTypeSymbol { IsUnboundGenericType: false, IsAnonymousType: false } named:
                return SubstituteNamedType(named);
            default:
                return type;
        }
    }

    private INamedTypeSymbol SubstituteNamedType(INamedTypeSymbol type)
    {
        if (type.IsTupleType)
        {
            var elements = type.TupleElements;
            var types = elements.Select(element => Substitute(element.Type)).ToImmutableArray();
            return types.Zip(elements, (actual, element) => ReferenceEquals(actual, element.Type)).All(same => same)
                ? type
                : (INamedTypeSymbol)model.Compilation.CreateTupleTypeSymbol(types,
                        elements.Select(element => element.IsImplicitlyDeclared ? null : element.Name).ToImmutableArray(),
                        elementNullableAnnotations: types.Select(actual => actual.NullableAnnotation).ToImmutableArray())
                    .WithNullableAnnotation(type.NullableAnnotation);
        }

        var containing = type.ContainingType is null ? null : SubstituteNamedType(type.ContainingType);
        var sameContaining = ReferenceEquals(containing, type.ContainingType);
        var arguments = type.TypeArguments.Select(Substitute).ToImmutableArray();
        if (sameContaining && arguments.Zip(type.TypeArguments, ReferenceEquals).All(same => same)) return type;

        var definition = sameContaining
            ? type.ConstructedFrom
            : containing!.GetTypeMembers(type.Name, type.Arity).First(member =>
                SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, type.OriginalDefinition));
        if (arguments.Length != 0)
            definition = definition.Construct(arguments, arguments.Select(argument => argument.NullableAnnotation).ToImmutableArray());
        return (INamedTypeSymbol)definition.WithNullableAnnotation(type.NullableAnnotation);
    }

    private static ImmutableArray<IParameterSymbol> GetParameters(ISymbol? member) => member switch
    {
        IMethodSymbol method => method.Parameters,
        IPropertySymbol property => property.Parameters,
        _ => ImmutableArray<IParameterSymbol>.Empty
    };

    /// <summary>Returns the parameters of a called member with the actual types.</summary>
    private ImmutableArray<IParameterSymbol> GetActualParameters(ISymbol? member)
    {
        if (typeArguments is not null && member is (IMethodSymbol or IPropertySymbol))
        {
            var owner = SubstituteNamedType(member.ContainingType);
            if (!ReferenceEquals(owner, member.ContainingType))
            {
                var original = (member as IMethodSymbol)?.TypeArguments;
                member = owner.GetMembers(member.Name).First(candidate =>
                    SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, member.OriginalDefinition));
                if (original is { Length: > 0 } arguments) member = Construct((IMethodSymbol)member, arguments);
            }
            else if (member is IMethodSymbol { TypeArguments.Length: > 0 } method)
            {
                member = Construct(method.ConstructedFrom, method.TypeArguments);
            }
        }

        return GetParameters(member);

        IMethodSymbol Construct(IMethodSymbol definition, ImmutableArray<ITypeSymbol> arguments)
        {
            var actual = arguments.Select(Substitute).ToImmutableArray();
            return definition.Construct(actual, actual.Select(argument => argument.NullableAnnotation).ToImmutableArray());
        }
    }

    private static bool ContainsUnnamedType(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => ContainsUnnamedType(array.ElementType),
        INamedTypeSymbol named => named.IsAnonymousType || named.TypeArguments.Any(ContainsUnnamedType) ||
                                  named.ContainingType is not null && ContainsUnnamedType(named.ContainingType),
        _ => false
    };

    public override SyntaxNode? VisitArgument(ArgumentSyntax node)
    {
        var rewritten = (ArgumentSyntax)base.VisitArgument(node)!;
        // Format(value) calls Format(object) in the helper. With an actual type it could select Format(int).
        return typeArguments is not null && CanQuerySemanticModel(node) && node.RefKindKeyword.IsKind(SyntaxKind.None) &&
               model.GetTypeInfo(node.Expression).Type is ITypeParameterSymbol
            ? rewritten.WithExpression(PreserveArgumentConversion(node.Expression, rewritten.Expression))
            : rewritten;
    }

    public override SyntaxNode? VisitNullableType(NullableTypeSyntax node) =>
        typeArguments is not null && CanQuerySemanticModel(node) && model.GetTypeInfo(node).Type is { TypeKind: not TypeKind.Error } type
            ? ParseTypeName(TypeName(type)).WithTriviaFrom(node)
            : base.VisitNullableType(node);

    private TypeSyntax TypeParameterSyntax(IdentifierNameSyntax node, ITypeParameterSymbol parameter)
    {
        // is, as and typeof do not accept a nullable reference type.
        var name = node.Parent is ParameterSyntax or ArrayTypeSyntax or TupleElementSyntax
            ? TypeName(parameter)
            : TypeName(parameter, NullableAnnotation.NotAnnotated);
        return ParseTypeName(name).WithTriviaFrom(node);
    }
}
