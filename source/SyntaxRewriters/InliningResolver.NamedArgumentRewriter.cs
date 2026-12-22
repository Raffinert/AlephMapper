#nullable enable

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Rewrites named arguments of constructor, method, delegate, and indexer calls that remain in a generated
/// expression into positional arguments. Update methods are ordinary C# and keep the original arguments.
/// </summary>
internal sealed partial class InliningResolver
{
    public override SyntaxNode? VisitArgumentList(ArgumentListSyntax node)
    {
        var rewritten = (ArgumentListSyntax)base.VisitArgumentList(node)!;
        return rewritten.WithArguments(RemoveArgumentNames(node, rewritten.Arguments));
    }

    public override SyntaxNode? VisitBracketedArgumentList(BracketedArgumentListSyntax node)
    {
        var rewritten = (BracketedArgumentListSyntax)base.VisitBracketedArgumentList(node)!;
        return rewritten.WithArguments(RemoveArgumentNames(node, rewritten.Arguments));
    }

    private SeparatedSyntaxList<ArgumentSyntax> RemoveArgumentNames(BaseArgumentListSyntax node,
        SeparatedSyntaxList<ArgumentSyntax> rewritten)
    {
        if (forUpdateMethod ||
            !node.Arguments.Any(argument => argument.NameColon is not null) ||
            node.Parent is not ExpressionSyntax call ||
            !CanQuerySemanticModel(call))
            return rewritten;

        var symbol = model.GetSymbolInfo(call).Symbol;
        var parameters = symbol switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol property => property.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty
        };
        if (parameters.IsEmpty ||
            !PositionalArguments.TryCreate(rewritten.ToArray(), parameters, nullablePolicy, out var positional) ||
            !PositionalArguments.TryCreate(node.Arguments.ToArray(), parameters, nullablePolicy, out var original))
            return rewritten;

        var pinTypes = SelectsAnotherOverload(call, symbol!, original.Select(binding => binding.Argument));
        var arguments = positional
            .Select(binding => pinTypes ? PinType(binding.Argument, binding.Parameter) : binding.Argument)
            .ToArray();
        return PositionalArguments.Layout(rewritten, arguments);
    }

    // Names take part in overload resolution, so the positional call may be ambiguous or bind elsewhere.
    private bool SelectsAnotherOverload(ExpressionSyntax call, ISymbol expected, IEnumerable<ArgumentSyntax> arguments)
    {
        var list = SeparatedList(arguments);
        ExpressionSyntax? positionalCall = call switch
        {
            InvocationExpressionSyntax invocation => invocation.WithArgumentList(ArgumentList(list)),
            ObjectCreationExpressionSyntax creation => creation.WithArgumentList(ArgumentList(list)).WithInitializer(null),
            ImplicitObjectCreationExpressionSyntax => ObjectCreationExpression(
                ParseTypeName(expected.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)), ArgumentList(list), null),
            ElementAccessExpressionSyntax access => access.WithArgumentList(BracketedArgumentList(list)),
            _ => null
        };
        if (positionalCall is null)
            return false;

        var info = model.GetSpeculativeSymbolInfo(call.SpanStart, positionalCall, SpeculativeBindingOption.BindAsExpression);
        return info.Symbol is null
            ? !info.CandidateSymbols.IsEmpty
            : !SymbolEqualityComparer.Default.Equals(info.Symbol, expected);
    }

    private ArgumentSyntax PinType(ArgumentSyntax argument, IParameterSymbol parameter)
    {
        if (parameter.IsParams || !argument.RefKindKeyword.IsKind(SyntaxKind.None))
            return argument;
        var type = ParseTypeName(TypeDisplay.ForSymbol(parameter.Type, parameter.Type.NullableAnnotation, nullablePolicy));
        return argument.WithExpression(
            CastExpression(type, ParenthesizedExpression(argument.Expression.WithoutTrivia())).WithTriviaFrom(argument.Expression));
    }
}
