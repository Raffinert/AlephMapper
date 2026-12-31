#nullable enable

using System.Collections.Generic;
using AlephMapper.Generation;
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
        out ExpressionSyntax body, bool includeUntyped = false, bool extensionExpansion = false, ExpressionSyntax? instance = null,
        ITypeSymbol? instanceType = null, IReadOnlyDictionary<ISymbol, IPropertySymbol>? storageReplacements = null)
    {
        var method = SymbolHelpers.Normalize(mapping.MethodSymbol);
        body = mapping.Body as ExpressionSyntax ?? LiteralExpression(Microsoft.CodeAnalysis.CSharp.SyntaxKind.DefaultLiteralExpression);
        if (IsCircularReference(method))
        {
            RecordCircularReference(method);
            return false;
        }
        if (_context.OversizedMethods.Contains(method) || !TryGetTypeArguments(invoked, mapping, out var arguments)) return false;
        var unnamedTypeCount = _context.UnnamedTypeCount;
        var inlinedCallCount = _context.InlinedCallCount++;
        var (problemCount, inaccessibleCount, circularCount) = (_context.ProblemCount, _context.InaccessibleMembers.Count, _context.CircularReferences.Count);
        var rollback = _context.CreateRollback();
        _context.CallStack.Add(method);
        try
        {
            _context.AddInlinedMethod(method, mapping);
            var child = new InliningResolver(mapping.SemanticModel, catalog, options,
                mapping.ReturnType, substitutions, _context, arguments)
            {
                _extensionExpansion = _extensionExpansion || extensionExpansion,
                _instance = instance,
                _instanceType = instanceType,
                _storageReplacements = storageReplacements
            };
            child.ReserveLocalNames(mapping.Body);
            body = child.PreserveReturnConversion(mapping, child.VisitBody(mapping), includeUntyped);
            // The call can infer an anonymous type, but the body cannot name it.
            var canInline = _context.UnnamedTypeCount == unnamedTypeCount;
            // The call works where the body does not. A problem in a type that is written for mappings can be fixed
            // there, so it is reported, but access to the private members of the helper's class is not a mistake.
            // A body with several statements is ordinary code everywhere.
            if (!extensionExpansion)
                canInline &= _context.InaccessibleMembers.Count == inaccessibleCount &&
                             (_context.ProblemCount == problemCount || instance is null && (mapping.Body is BlockSyntax
                                 ? MappingAnalysisFactory.IsMarked(method) && _context.CircularReferences.Count != circularCount
                                 : MappingAnalysisFactory.IsMapper(method.ContainingType)));
            // The length is already known: the syntax tree stores it.
            if (body.FullSpan.Length > InliningContext.MaxInlinedLength ||
                _context.InlinedCallCount - inlinedCallCount > InliningContext.MaxInlinedCalls)
            {
                _context.OversizedMethods.Add(method);
                canInline = false;
            }
            if (canInline) return true;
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
        // The returned values of a block are already converted.
        if (mapping.Body is not ExpressionSyntax original) return body;
        var info = mapping.SemanticModel.GetTypeInfo(original);
        if ((info.Type is not null || includeUntyped) &&
            SymbolEqualityComparer.Default.Equals(info.ConvertedType, mapping.ReturnType) &&
            !SymbolEqualityComparer.Default.Equals(info.Type, mapping.ReturnType))
            body = CastExpression(ParseTypeName(TypeName(mapping.ReturnType)), ParenthesizedExpression(body));
        return body;
    }
}
