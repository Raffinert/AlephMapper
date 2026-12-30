#nullable enable

using System.Collections.Generic;
using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    private bool TryExpandBody(MappingAnalysis mapping, IMethodSymbol invoked,
        IReadOnlyDictionary<IParameterSymbol, ExpressionSyntax>? substitutions,
        out ExpressionSyntax body, bool includeUntyped = false, bool extensionExpansion = false)
    {
        var method = SymbolHelpers.Normalize(mapping.MethodSymbol);
        body = mapping.BodyExpression;
        if (IsCircularReference(method))
        {
            RecordCircularReference(method);
            return false;
        }
        if (!TryGetTypeArguments(invoked, mapping, out var arguments)) return false;
        var unnamedTypeCount = _context.UnnamedTypeCount;
        var rollback = _context.CreateRollback();
        _context.CallStack.Add(method);
        try
        {
            _context.InlinedMethods[method] = mapping;
            var child = new InliningResolver(mapping.SemanticModel, catalog, options,
                mapping.ReturnType, substitutions, _context, arguments)
            {
                _extensionExpansion = _extensionExpansion || extensionExpansion
            };
            body = child.PreserveReturnConversion(mapping, (ExpressionSyntax)child.Visit(mapping.BodyExpression)!, includeUntyped);
            // The call can infer an anonymous type, but the body cannot name it.
            if (_context.UnnamedTypeCount == unnamedTypeCount) return true;
            rollback();
            return false;
        }
        finally
        {
            _context.CallStack.Remove(method);
            _context.UnnamedTypeCount = unnamedTypeCount;
        }
    }

    private ExpressionSyntax PreserveReturnConversion(MappingAnalysis mapping, ExpressionSyntax body, bool includeUntyped)
    {
        body = body.WithoutTrivia();
        var info = mapping.SemanticModel.GetTypeInfo(mapping.BodyExpression);
        if ((info.Type is not null || includeUntyped) &&
            SymbolEqualityComparer.Default.Equals(info.ConvertedType, mapping.ReturnType) &&
            !SymbolEqualityComparer.Default.Equals(info.Type, mapping.ReturnType))
            body = CastExpression(ParseTypeName(TypeName(mapping.ReturnType)), ParenthesizedExpression(body));
        return body;
    }
}
