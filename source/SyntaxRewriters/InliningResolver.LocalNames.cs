#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Gives the variables that an inlined helper declares in its expression, such as <c>out var n</c>, names that are not
/// used in the generated member yet. A helper can be inlined more than once.
/// </summary>
internal sealed partial class InliningResolver
{
    private readonly Dictionary<ISymbol, string> _localNames = new(SymbolEqualityComparer.Default);

    private void ReserveLocalNames(SyntaxNode body)
    {
        var usedNames = _context.UsedNames ??= new HashSet<string>(StringComparer.Ordinal);
        var ownNames = new HashSet<string>(GetIdentifiers(body), StringComparer.Ordinal);
        foreach (var designation in body.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
        {
            var name = designation.Identifier.ValueText;
            if (!usedNames.Contains(name) || model.GetDeclaredSymbol(designation) is not { } symbol) continue;

            var index = 1;
            while (usedNames.Contains(name + index) || !ownNames.Add(name + index)) index++;
            _localNames[symbol] = name + index;
        }
        usedNames.UnionWith(ownNames);
    }

    public override SyntaxNode? VisitSingleVariableDesignation(SingleVariableDesignationSyntax node) =>
        CanQuerySemanticModel(node) && model.GetDeclaredSymbol(node) is { } symbol && _localNames.TryGetValue(symbol, out var name)
            ? node.WithIdentifier(IdentifierNames.Token(name).WithTriviaFrom(node.Identifier))
            : base.VisitSingleVariableDesignation(node);

    public override SyntaxNode? VisitDeclarationExpression(DeclarationExpressionSyntax node)
    {
        var rewritten = (DeclarationExpressionSyntax)base.VisitDeclarationExpression(node)!;
        return node.Type.IsVar ? rewritten : rewritten.WithType(GetFullyQualifiedTypeSyntax(node.Type, rewritten.Type));
    }

    /// <summary>Whether the argument declares a variable, and replacing the parameter would not write it exactly once.</summary>
    private static bool RepeatsDeclaration(ExpressionSyntax argument, IParameterSymbol parameter, MappingAnalysis mapping) =>
        argument.DescendantNodesAndSelf().Any(static node => node is SingleVariableDesignationSyntax) &&
        mapping.Body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Count(name => name.Identifier.ValueText == parameter.Name) != 1;

    private static HashSet<string> CollectUsedNames(SyntaxNode body)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "dest" };
        names.UnionWith(GetIdentifiers(body.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? body));
        // The receiver of an extension block.
        if (body.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.ParameterList is { } parameters)
            names.UnionWith(GetIdentifiers(parameters));
        return names;
    }

    private static IEnumerable<string> GetIdentifiers(SyntaxNode node) => node.DescendantTokens()
        .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
        .Select(static token => token.ValueText);
}
