#nullable enable

using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        var member = CanQuerySemanticModel(node) ? model.GetSymbolInfo(node).Symbol : null;
        if (member is not null && _storageReplacements is not null && _storageReplacements.TryGetValue(member, out var replacement))
            return ReadProperty((ExpressionSyntax)Visit(node.Expression)!, replacement).WithTriviaFrom(node);
        if (member is IPropertySymbol property && RoslynCompatibility.IsExtensionType(property.ContainingType))
            return RewriteExtensionProperty(node, property, node.Expression);
        if (member is IPropertySymbol { IsStatic: false } instanceProperty && CanInlineProperties && ComputedProperty.IsComputed(instanceProperty, model.Compilation) &&
            TryInlineProperty(node, instanceProperty, VisitOnce(node.Expression).WithoutTrivia(),
                node.Expression is ThisExpressionSyntax && _instanceType is not null ? _instanceType : model.GetTypeInfo(node.Expression).Type,
                isSource: node.Expression is ThisExpressionSyntax || IsSourcePath(node.Expression)) is { } propertyBody)
            return propertyBody;
        if (member is IMethodSymbol method && RoslynCompatibility.IsExtensionType(method.ContainingType) &&
            !(node.Parent is InvocationExpressionSyntax invocation && invocation.Expression == node))
            return UnsupportedExtension(node, method);
        if (TryRewriteExpandedDependency(node, member, out var constant)) return constant;

        var rewritten = (MemberAccessExpressionSyntax?)base.VisitMemberAccessExpression(node);
        if (rewritten is null || member is not { IsStatic: true, ContainingType: { } containingType })
            return rewritten;

        var typeName = TypeName(containingType);
        return QualifyMember(rewritten.Name, ParseTypeName(typeName).WithTriviaFrom(rewritten.Expression))
            .WithTriviaFrom(rewritten);
    }

    private bool TryRewriteExpandedName(SimpleNameSyntax original, SimpleNameSyntax rewritten, ISymbol? symbol,
        out ExpressionSyntax result)
    {
        result = rewritten;
        if (!_extensionExpansion || symbol is not { IsStatic: true, ContainingType: { } owner } ||
            symbol is not (IFieldSymbol or IPropertySymbol or IMethodSymbol) ||
            original.Parent is MemberAccessExpressionSyntax access && access.Name == original)
            return false;
        if (TryRewriteExpandedDependency(original, symbol, out result)) return true;
        result = QualifyMember(rewritten, ParseName(QualifiedName(owner)))
            .WithTriviaFrom(original);
        return true;
    }

    private bool TryQualifyStaticName(SimpleNameSyntax original, SimpleNameSyntax rewritten,
        ISymbol? symbol, out ExpressionSyntax result)
    {
        result = rewritten;
        if (symbol is not { IsStatic: true, ContainingType: { } owner } ||
            symbol is not (IFieldSymbol or IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }) ||
            original.Parent is MemberAccessExpressionSyntax { Name: var name } && name == original ||
            original.Parent is QualifiedNameSyntax { Right: var right } && right == original)
            return false;

        result = QualifyMember(rewritten,
                ParseName(QualifiedName(owner)))
            .WithTriviaFrom(original);
        return true;
    }

    private bool TryRewriteExpandedDependency(SyntaxNode original, ISymbol? symbol, out ExpressionSyntax result)
    {
        result = null!;
        if (symbol is null || IsAccessibleFromOutput(symbol)) return false;
        if (symbol is IFieldSymbol { IsConst: true } field && field.Type.TypeKind != TypeKind.Enum)
        {
            result = ExtensionConstant(field).WithTriviaFrom(original);
            return true;
        }
        ReportInaccessible(symbol);
        return false;
    }

    /// <summary>
    /// Handles a name in the body of an inlined helper that the generated code cannot use, such as a private member of
    /// the helper's class. A constant is replaced with its value, and other members are reported.
    /// </summary>
    private bool TryRewriteInaccessibleName(IdentifierNameSyntax node, ISymbol? symbol, out ExpressionSyntax constant)
    {
        constant = null!;
        switch (node.Parent)
        {
            // The whole access is handled instead of its name.
            case MemberAccessExpressionSyntax access when access.Name == node:
            case MemberBindingExpressionSyntax:
                return false;
            case QualifiedNameSyntax qualified when qualified.Right == node:
                ReportInaccessible(symbol);
                return false;
            case AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment when assignment.Left == node:
                ReportInaccessible(symbol);
                if (symbol is IPropertySymbol { SetMethod: { } setter } property && !IsAccessibleFromOutput(setter) &&
                    assignment.Right is not InitializerExpressionSyntax)
                    ReportInaccessible(setter, property);
                return false;
            default:
                return TryRewriteExpandedDependency(node, symbol, out constant);
        }
    }

    /// <summary>
    /// Returns whether the mapper that receives the generated code can use the symbol. The body of the mapping itself is
    /// already there, so apart from file-local types only the code of inlined helpers can fail this check.
    /// </summary>
    private bool IsAccessibleFromOutput(ISymbol symbol)
    {
        if (symbol is IFieldSymbol or IPropertySymbol or IMethodSymbol or INamedTypeSymbol && SymbolHelpers.IsFileLocal(symbol))
            return false;
        if (_context.CallStack.Count == 0 || _context.OutputType is null ||
            symbol is not (IFieldSymbol or IPropertySymbol or IMethodSymbol or INamedTypeSymbol))
            return true;
        // A reduced extension method has no accessibility of its own.
        return model.Compilation.IsSymbolAccessibleWithin((symbol as IMethodSymbol)?.ReducedFrom ?? symbol, _context.OutputType);
    }

    private void ReportInaccessible(ISymbol? symbol, ISymbol? reported = null)
    {
        if (symbol is null || IsAccessibleFromOutput(symbol)) return;
        if (_extensionExpansion)
            _context.UnsupportedExtensions.Add((reported ?? symbol, "an expanded body references an inaccessible member"));
        _context.InaccessibleMembers.Add(reported ?? symbol);
    }

    private static MemberAccessExpressionSyntax QualifyMember(SimpleNameSyntax name, ExpressionSyntax owner) =>
        MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, owner, name);

    private static ExpressionSyntax ExtensionConstant(IFieldSymbol field)
    {
        ExpressionSyntax value = field.ConstantValue switch
        {
            null => LiteralExpression(SyntaxKind.NullLiteralExpression),
            string text => LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(text)),
            char character => LiteralExpression(SyntaxKind.CharacterLiteralExpression, Literal(character)),
            bool boolean => LiteralExpression(boolean ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression),
            float number when float.IsNaN(number) || float.IsInfinity(number) => ParseExpression(
                "global::System.Single." + (float.IsNaN(number) ? "NaN" : number > 0 ? "PositiveInfinity" : "NegativeInfinity")),
            double number when double.IsNaN(number) || double.IsInfinity(number) => ParseExpression(
                "global::System.Double." + (double.IsNaN(number) ? "NaN" : number > 0 ? "PositiveInfinity" : "NegativeInfinity")),
            float number => LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(number)),
            double number => LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(number)),
            decimal number => LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(number)),
            _ => ParseExpression(Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatPrimitive(
                field.ConstantValue, quoteStrings: true, useHexadecimalNumbers: false)!)
        };
        return ParenthesizedExpression(CastExpression(ParseTypeName(field.Type.ToDisplayString(
            SymbolDisplayFormat.FullyQualifiedFormat)), ParenthesizedExpression(value)));
    }

}
