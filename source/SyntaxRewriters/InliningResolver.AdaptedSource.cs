#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Adaptation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>Finds the types that <c>[Adapt]</c> uses instead of the types of the template.</summary>
internal sealed partial class InliningResolver
{
    private const string AdaptedPathAnnotation = "AlephMapper.AdaptedPath";

    /// <summary>Returns the type of the expression, taking the adapted source into account.</summary>
    private ITypeSymbol? GetActualType(ExpressionSyntax expression)
    {
        if (options.AdaptedSource is { } adapted && TryGetSourcePath(expression) is { } path)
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

        return model.GetTypeInfo(expression).Type is { } type ? Substitute(type) : null;
    }

    /// <summary>Returns the member that the expression reads, taking the adapted source into account.</summary>
    private ISymbol? GetActualMember(ExpressionSyntax expression) =>
        TryGetAdaptedMember(expression) ?? model.GetSymbolInfo(expression).Symbol;

    private ISymbol? TryGetAdaptedMember(ExpressionSyntax expression) =>
        options.AdaptedSource is { } adapted &&
        TryGetSourcePath(expression) is { Count: > 0 } path &&
        AdaptationValidator.TryResolveReadablePath(adapted.Type, path, out var member)
            ? member
            : null;

    /// <summary>
    /// Stores the path of an argument from the adapted source, so the body of the called helper can find the type of
    /// its parameter. An argument with a conversion has the type of the parameter.
    /// </summary>
    private ExpressionSyntax AnnotateAdaptedPath(ExpressionSyntax? original, ExpressionSyntax argument, ITypeSymbol parameterType) =>
        original is not null && options.AdaptedSource is not null && CanQuerySemanticModel(original) &&
        SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(original).Type, parameterType) &&
        TryGetSourcePath(original) is { } path
            ? argument.WithAdditionalAnnotations(new SyntaxAnnotation(AdaptedPathAnnotation, string.Join(".", path)))
            : argument;

    /// <summary>Returns the member names from the adapted source to the expression, including through <c>?.</c>.</summary>
    private IReadOnlyList<string>? TryGetSourcePath(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierNameSyntax identifier:
                return model.GetSymbolInfo(identifier).Symbol is IParameterSymbol parameter ? GetParameterPath(parameter) : null;
            case ParenthesizedExpressionSyntax parenthesized:
                return TryGetSourcePath(parenthesized.Expression);
            case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                return TryGetSourcePath(postfix.Operand);
            case ConditionalAccessExpressionSyntax conditional:
                return TryGetSourcePath(conditional.WhenNotNull);
            case MemberAccessExpressionSyntax access:
                return Append(TryGetSourcePath(access.Expression), access.Name);
            case MemberBindingExpressionSyntax binding:
                var owner = binding.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                    .First(conditional => conditional.WhenNotNull.Span.Contains(binding.Span));
                return Append(TryGetSourcePath(owner.Expression), binding.Name);
            default:
                return null;
        }

        static IReadOnlyList<string>? Append(IReadOnlyList<string>? path, SimpleNameSyntax name) =>
            path is null ? null : [.. path, name.Identifier.ValueText];
    }

    private IReadOnlyList<string>? GetParameterPath(IParameterSymbol parameter)
    {
        if (SymbolEqualityComparer.Default.Equals(parameter, options.AdaptedSource?.Parameter))
        {
            return [];
        }

        return parameterSubstitutions is not null &&
               parameterSubstitutions.TryGetValue(parameter, out var argument) &&
               argument.GetAnnotations(AdaptedPathAnnotation).FirstOrDefault()?.Data is { } path
            ? path.Length == 0 ? [] : path.Split('.')
            : null;
    }
}
