#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node)
    {
        var count = 0;
        var names = _context.LambdaParameters.Count;
        try
        {
            var parameter = RenameLambdaParameter(node.Parameter, ref count);
            return node.WithParameter(parameter).WithBody(VisitLambdaBody(node));
        }
        finally { LeaveLambda(count, names); }
    }

    public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node)
    {
        var count = 0;
        var names = _context.LambdaParameters.Count;
        try
        {
            var parameters = node.ParameterList.Parameters.Select(p => RenameLambdaParameter(p, ref count)).ToArray();
            return node.WithParameterList(node.ParameterList.WithParameters(SeparatedList(parameters)))
                .WithBody(VisitLambdaBody(node));
        }
        finally { LeaveLambda(count, names); }
    }

    private CSharpSyntaxNode VisitLambdaBody(LambdaExpressionSyntax node)
    {
        var isExpressionTree = CanQuerySemanticModel(node) &&
            NullConditionalAnalyzer.IsExpressionTree(model.GetTypeInfo(node).ConvertedType);
        if (isExpressionTree) _context.ExpressionLambdaDepth++;
        try
        {
            return (CSharpSyntaxNode)Visit(node.Body)!;
        }
        finally
        {
            if (isExpressionTree) _context.ExpressionLambdaDepth--;
        }
    }

    public override SyntaxNode? VisitAnonymousObjectMemberDeclarator(AnonymousObjectMemberDeclaratorSyntax node)
    {
        var rewritten = (AnonymousObjectMemberDeclaratorSyntax)base.VisitAnonymousObjectMemberDeclarator(node)!;
        if (node.NameEquals is not null || node.Parent is not AnonymousObjectCreationExpressionSyntax creation ||
            !CanQuerySemanticModel(creation) ||
            model.GetOperation(creation) is not Microsoft.CodeAnalysis.Operations.IAnonymousObjectCreationOperation operation)
            return rewritten;
        var index = creation.Initializers.IndexOf(node);
        if (index < 0 || operation.Initializers[index] is not Microsoft.CodeAnalysis.Operations.ISimpleAssignmentOperation
            { Target: Microsoft.CodeAnalysis.Operations.IPropertyReferenceOperation property }) return rewritten;
        var inferredName = rewritten.Expression switch
        {
            IdentifierNameSyntax name => name.Identifier.ValueText,
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            _ => null
        };
        if (inferredName == property.Property.Name) return rewritten;
        return rewritten.WithNameEquals(NameEquals(IdentifierName(Identifier("@" + property.Property.Name))));
    }

    private void LeaveLambda(int renamedCount, int outerNameCount)
    {
        while (renamedCount-- > 0) _lambdaVariables.Pop();
        _context.LambdaParameters.RemoveRange(outerNameCount, _context.LambdaParameters.Count - outerNameCount);
    }

    private const string RenamedParameterPrefix = "__amLambda";

    /// <summary>The names in a file that a renamed parameter could repeat.</summary>
    private static readonly ConditionalWeakTable<SyntaxTree, string[]> ReservedNames = new();

    private ParameterSyntax RenameLambdaParameter(ParameterSyntax parameter, ref int count)
    {
        // The values that can be written in the body of the lambda. They have names of other scopes.
        var values = (parameterSubstitutions?.Values ?? []).Concat(_patternVariables.Values).ToList();
        if (_instance is not null) values.Add(_instance);
        if (!CanQuerySemanticModel(parameter) || model.GetDeclaredSymbol(parameter) is not IParameterSymbol symbol ||
            !_context.LambdaParameters.Contains(symbol.Name) &&
            !values.Any(v => v.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == symbol.Name)))
        {
            _context.LambdaParameters.Add(parameter.Identifier.ValueText);
            return (ParameterSyntax)base.VisitParameter(parameter)!;
        }
        var used = new HashSet<string>(ReservedNames.GetValue(parameter.SyntaxTree, static tree => tree.GetRoot().DescendantTokens()
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText)
            .Where(name => name.StartsWith(RenamedParameterPrefix, StringComparison.Ordinal)).ToArray()), StringComparer.Ordinal);
        used.UnionWith(values.SelectMany(v => v.DescendantTokens())
            .Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText));
        used.UnionWith(_lambdaVariables.Select(v => ((IdentifierNameSyntax)v.Replacement).Identifier.ValueText));
        used.UnionWith(_context.LambdaParameters);
        var index = 0;
        string name;
        do { name = RenamedParameterPrefix + index++; } while (used.Contains(name));
        _lambdaVariables.Push((symbol, IdentifierName(name)));
        _context.LambdaParameters.Add(name);
        count++;
        return ((ParameterSyntax)base.VisitParameter(parameter)!).WithIdentifier(Identifier(name).WithTriviaFrom(parameter.Identifier));
    }
}
