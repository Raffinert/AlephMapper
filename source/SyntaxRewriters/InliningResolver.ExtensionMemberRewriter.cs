#nullable enable

using System.Collections.Generic;
using AlephMapper.Generation;
using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    private SyntaxNode? RewriteExtensionCall(InvocationExpressionSyntax node, IMethodSymbol method)
    {
        if (IsAfterPreservedOperator(node, method))
            return node;
        // Like any other method, it can be called where its body cannot be used.
        return catalog.TryGetValue(method, out var mapping) &&
               TryBindCallArguments(node, method, mapping, out var substitutions) &&
               TryExpandBody(mapping, mapping.MethodSymbol, substitutions, out var body, includeUntyped: true)
            ? Group(body, node)
            : KeepCall(node, method);
    }

    private SyntaxNode RewriteExtensionProperty(ExpressionSyntax node, IPropertySymbol property,
        ExpressionSyntax receiver, bool receiverAlreadyVisited = false)
    {
        if (!catalog.TryGetProperty(property, out var mapping)) return UnsupportedExtension(node, property);
        return ExpandExtension(node, mapping, BindExtensionReceiver(mapping, receiver, receiverAlreadyVisited));
    }

    private Dictionary<IParameterSymbol, ExpressionSyntax> BindExtensionReceiver(MappingAnalysis mapping,
        ExpressionSyntax receiver, bool alreadyVisited)
    {
        return new Dictionary<IParameterSymbol, ExpressionSyntax>(SymbolEqualityComparer.Default)
        {
            [mapping.ReceiverSymbol] = BindReceiver(receiver, alreadyVisited, mapping.ReceiverSymbol.Type)
        };
    }

    private SyntaxNode UnsupportedExtension(SyntaxNode original, ISymbol member)
    {
        _context.UnsupportedExtensions.Add((member, MappingAnalysisFactory.ExtensionUnsupportedReason(member) ?? "the receiver or arguments could not be bound to a source expression body"));
        return original;
    }

    private SyntaxNode ExpandExtension(SyntaxNode original, MappingAnalysis mapping,
        IReadOnlyDictionary<IParameterSymbol, ExpressionSyntax> substitutions)
    {
        if (!TryExpandBody(mapping, mapping.MethodSymbol, substitutions, out var body, includeUntyped: true, extensionExpansion: true)) return original;
        return Group(body, original);
    }

    private static SyntaxNode Group(ExpressionSyntax body, SyntaxNode original) =>
        (body is ObjectCreationExpressionSyntax ? body : ParenthesizedExpression(body)).WithTriviaFrom(original);
}
