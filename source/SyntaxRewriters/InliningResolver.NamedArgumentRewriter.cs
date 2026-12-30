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
/// Rewrites named arguments of constructor, method, delegate, and indexer calls that remain in a generated
/// expression into positional arguments, and adds the omitted optional arguments that an expression tree requires
/// before C# 14. Update methods are ordinary C# and keep the original arguments.
/// </summary>
internal sealed partial class InliningResolver
{
    public override SyntaxNode? VisitArgumentList(ArgumentListSyntax node)
    {
        var rewritten = (ArgumentListSyntax)base.VisitArgumentList(node)!;
        return rewritten.WithArguments(MakeArgumentsExplicit(node.Parent, node.Arguments, rewritten.Arguments));
    }

    public override SyntaxNode? VisitBracketedArgumentList(BracketedArgumentListSyntax node)
    {
        var rewritten = (BracketedArgumentListSyntax)base.VisitBracketedArgumentList(node)!;
        return rewritten.WithArguments(MakeArgumentsExplicit(node.Parent, node.Arguments, rewritten.Arguments));
    }

    /// <summary>Adds the omitted arguments of <c>new T { ... }</c>, which has no argument list to visit.</summary>
    private ObjectCreationExpressionSyntax AddOmittedArguments(ExpressionSyntax original, ObjectCreationExpressionSyntax rewritten)
    {
        var arguments = MakeArgumentsExplicit(original, default, default);
        return arguments.Count == 0
            ? rewritten
            : rewritten.WithType(rewritten.Type.WithoutTrailingTrivia())
                .WithArgumentList(ArgumentList(arguments).WithTrailingTrivia(rewritten.Type.GetTrailingTrivia()));
    }

    /// <summary>C# 14 allows expression trees to omit optional arguments. Earlier versions report CS0854.</summary>
    private bool RequiresOptionalArguments =>
        CurrentTarget == GenerationTarget.Expression &&
        model.SyntaxTree.Options is CSharpParseOptions { LanguageVersion: < (LanguageVersion)1400 };

    private SeparatedSyntaxList<ArgumentSyntax> MakeArgumentsExplicit(SyntaxNode? parent,
        SeparatedSyntaxList<ArgumentSyntax> source, SeparatedSyntaxList<ArgumentSyntax> rewritten)
    {
        var hasNames = source.Any(argument => argument.NameColon is not null);
        if (options.Target == GenerationTarget.Update ||
            !hasNames && !RequiresOptionalArguments ||
            parent is not ExpressionSyntax call ||
            !CanQuerySemanticModel(call))
            return rewritten;

        var symbol = model.GetSymbolInfo(call).Symbol;
        var parameters = GetParameters(symbol);
        var omitsArguments = source.Count < parameters.Count(parameter => !parameter.IsParams);
        if (!hasNames && !omitsArguments ||
            parameters.IsEmpty ||
            !PositionalArguments.TryCreate(rewritten.ToArray(), GetActualParameters(symbol), options.NullablePolicy, out var positional) ||
            !PositionalArguments.TryCreate(source.ToArray(), parameters, options.NullablePolicy, out var original))
            return rewritten;

        var pinTypes = SelectsAnotherOverload(call, symbol!, original.Select(binding => binding.Argument));
        var arguments = positional
            .Select(binding => pinTypes ? PositionalArguments.PinType(binding.Argument, binding.Parameter, options.NullablePolicy) : binding.Argument)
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
}
