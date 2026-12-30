#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.Helpers;

/// <summary>
/// Converts argument lists containing named arguments into positional ones. Expression trees allow
/// neither named arguments (CS0853) nor omitted optional arguments (CS0854).
/// </summary>
internal static class PositionalArguments
{
    // Remember how an argument was written, so an adapted destination can bind it by name again.
    private const string NameAnnotation = "AlephMapper.ArgumentName";
    private const string DefaultAnnotation = "AlephMapper.DefaultArgument";
    private const string PinnedTypeAnnotation = "AlephMapper.PinnedArgumentType";

    /// <summary>
    /// Orders <paramref name="arguments"/> by parameter, drops their names, and makes omitted optional
    /// parameters explicit. Returns false when that cannot be done without changing the call.
    /// </summary>
    public static bool TryCreate(
        IReadOnlyList<ArgumentSyntax> arguments,
        ImmutableArray<IParameterSymbol> parameters,
        NullablePolicy nullablePolicy,
        out List<(ArgumentSyntax Argument, IParameterSymbol Parameter)> positional)
    {
        positional = [];
        var slots = new List<ArgumentSyntax>?[parameters.Length];
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var name = argument.NameColon?.Name.Identifier.ValueText;
            var slot = name is null
                ? Math.Min(index, parameters.Length - 1)
                : IndexOf(parameters, name);
            if (slot < 0 || (slots[slot] is not null && !(name is null && parameters[slot].IsParams)))
                return false;

            var unnamed = argument.WithNameColon(null).WithTriviaFrom(argument);
            if (name is not null)
                unnamed = unnamed.WithAdditionalAnnotations(new SyntaxAnnotation(NameAnnotation, name));
            (slots[slot] ??= []).Add(unnamed);
        }

        for (var slot = 0; slot < slots.Length; slot++)
        {
            var parameter = parameters[slot];
            if (slots[slot] is { } supplied)
            {
                positional.AddRange(supplied.Select(argument => (argument, parameter)));
            }
            else if (!parameter.IsParams)
            {
                if (!TryCreateDefaultValue(parameter, nullablePolicy, out var value))
                    return false;
                positional.Add((Argument(value).WithAdditionalAnnotations(new SyntaxAnnotation(DefaultAnnotation)), parameter));
            }
        }

        return true;
    }

    /// <summary>Applies positional arguments to a list while keeping its line layout.</summary>
    public static SeparatedSyntaxList<ArgumentSyntax> Layout(
        SeparatedSyntaxList<ArgumentSyntax> original,
        IReadOnlyList<ArgumentSyntax> arguments)
    {
        if (original.Count == 0)
            return SeparatedList(arguments, Enumerable.Repeat(
                Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space), Math.Max(0, arguments.Count - 1)));

        var last = original.Count - 1;
        var separators = original.GetSeparators().ToList();
        while (separators.Count < arguments.Count - 1)
            separators.Add(separators.Count > 0 ? separators[separators.Count - 1] : Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space));

        return SeparatedList(
            arguments.Select((argument, index) => argument
                .WithLeadingTrivia(original[Math.Min(index, last)].GetLeadingTrivia())
                .WithTrailingTrivia(index == arguments.Count - 1 ? original[last].GetTrailingTrivia() : default)),
            separators.Take(Math.Max(0, arguments.Count - 1)));
    }

    /// <summary>Casts an argument to its parameter type, so that no other overload is a better match.</summary>
    public static ArgumentSyntax PinType(ArgumentSyntax argument, IParameterSymbol parameter, NullablePolicy nullablePolicy)
    {
        if (parameter.IsParams || !argument.RefKindKeyword.IsKind(SyntaxKind.None))
            return argument;
        var type = ParameterType(parameter, nullablePolicy);
        return argument
            .WithExpression(CastExpression(type, ParenthesizedExpression(argument.Expression.WithoutTrivia())).WithTriviaFrom(argument.Expression))
            .WithAdditionalAnnotations(new SyntaxAnnotation(PinnedTypeAnnotation));
    }

    /// <summary>
    /// Rebinds arguments that were written with names or omitted to a constructor of another type. The constructor may
    /// declare the same parameters in a different order, or have other optional parameters. The adapted argument types are not known here, so
    /// overloads cannot be resolved: unless exactly one constructor can take the call, the names are restored
    /// and the compiler selects the overload, or reports an error, instead of values being swapped silently.
    /// </summary>
    public static ArgumentListSyntax Rebind(ArgumentListSyntax list, ITypeSymbol targetType, NullablePolicy nullablePolicy)
    {
        if (!list.Arguments.Any(argument => argument.HasAnnotations(NameAnnotation) || argument.HasAnnotations(DefaultAnnotation)))
            return list;

        var named = list.Arguments
            .Where(argument => !argument.HasAnnotations(DefaultAnnotation))
            .Select(RestoreOriginal)
            .ToArray();

        var constructors = ((targetType as INamedTypeSymbol)?.InstanceConstructors ?? ImmutableArray<IMethodSymbol>.Empty)
            .Where(constructor => constructor.DeclaredAccessibility is not (Accessibility.Private or Accessibility.Protected))
            .ToArray();
        var bindings = constructors
            .Select(constructor => TryCreate(named, constructor.Parameters, nullablePolicy, out var positional) ? positional : null)
            .Where(positional => positional is not null)
            .ToArray();

        var arguments = bindings.Length == 1 &&
                        constructors.Count(constructor => AcceptsCount(constructor, bindings[0]!.Count)) == 1
            ? bindings[0]!.Select(bound => bound.Argument).ToArray()
            : named;
        return list.WithArguments(Layout(list.Arguments, arguments));
    }

    private static bool AcceptsCount(IMethodSymbol constructor, int count) =>
        constructor.Parameters.Count(parameter => !parameter.IsOptional && !parameter.IsParams) <= count &&
        (count <= constructor.Parameters.Length || constructor.Parameters.Any(parameter => parameter.IsParams));

    private static ArgumentSyntax RestoreOriginal(ArgumentSyntax argument)
    {
        // The cast pins an overload of the original type and does not apply to the adapted one.
        if (argument.HasAnnotations(PinnedTypeAnnotation) &&
            argument.Expression is CastExpressionSyntax { Expression: ParenthesizedExpressionSyntax pinned })
            argument = argument.WithExpression(pinned.Expression);

        var name = argument.GetAnnotations(NameAnnotation).FirstOrDefault()?.Data;
        return name is null
            ? argument
            : argument.WithoutTrivia()
                .WithNameColon(NameColon(IdentifierName(EscapedIdentifier(name)))
                    .WithColonToken(Token(SyntaxKind.ColonToken).WithTrailingTrivia(Space)));
    }

    private static SyntaxToken EscapedIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
            ? Identifier(name)
            : VerbatimIdentifier(default, name, name, default);

    private static TypeSyntax ParameterType(IParameterSymbol parameter, NullablePolicy nullablePolicy)
    {
        // For T?, where T is an unconstrained type parameter, int is annotated but still means int.
        var annotation = parameter.Type.IsValueType ? NullableAnnotation.NotAnnotated : parameter.Type.NullableAnnotation;
        return ParseTypeName(TypeDisplay.ForSymbol(parameter.Type, annotation, nullablePolicy));
    }

    private static int IndexOf(ImmutableArray<IParameterSymbol> parameters, string name)
    {
        for (var index = 0; index < parameters.Length; index++)
            if (parameters[index].Name == name)
                return index;
        return -1;
    }

    private static bool TryCreateDefaultValue(IParameterSymbol parameter, NullablePolicy nullablePolicy, out ExpressionSyntax value)
    {
        value = null!;
        // Caller info is supplied by the compiler from the call site and is not the declared default.
        if (!parameter.HasExplicitDefaultValue || parameter.GetAttributes().Any(attribute =>
                attribute.AttributeClass is { } type &&
                type.Name.StartsWith("Caller", StringComparison.Ordinal) &&
                type.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices"))
            return false;

        var typeName = ParameterType(parameter, nullablePolicy);
        ExpressionSyntax? literal = parameter.ExplicitDefaultValue switch
        {
            null => DefaultExpression(typeName),
            true => LiteralExpression(SyntaxKind.TrueLiteralExpression),
            false => LiteralExpression(SyntaxKind.FalseLiteralExpression),
            string text => LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(text)),
            char character => LiteralExpression(SyntaxKind.CharacterLiteralExpression, Literal(character)),
            double number when double.IsNaN(number) || double.IsInfinity(number) => null,
            float number when float.IsNaN(number) || float.IsInfinity(number) => null,
            double number => Number(Literal(number)),
            float number => Number(Literal(number)),
            decimal number => Number(Literal(number)),
            long number => Number(Literal(number)),
            ulong number => Number(Literal(number)),
            uint number => Number(Literal(number)),
            int number => Number(Literal(number)),
            short number => Number(Literal(number)),
            ushort number => Number(Literal(number)),
            byte number => Number(Literal(number)),
            sbyte number => Number(Literal(number)),
            _ => null
        };
        if (literal is null)
            return false;

        var hasLiteralType = parameter.ExplicitDefaultValue is null || parameter.Type.SpecialType is
            SpecialType.System_Boolean or SpecialType.System_String or SpecialType.System_Char or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
        value = hasLiteralType ? literal : CastExpression(typeName, ParenthesizedExpression(literal));
        return true;

        static ExpressionSyntax Number(SyntaxToken token) => LiteralExpression(SyntaxKind.NumericLiteralExpression, token);
    }
}
