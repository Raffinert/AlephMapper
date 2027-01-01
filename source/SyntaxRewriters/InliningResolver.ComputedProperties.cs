#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Generation;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Replaces a property that is calculated from other properties, such as <c>Total => Price * Quantity</c>, with its
/// body. A LINQ provider does not know such a property and would load the whole object to calculate it.
/// </summary>
internal sealed partial class InliningResolver
{
    /// <summary>The object whose property is being expanded. It replaces <c>this</c>.</summary>
    private ExpressionSyntax? _instance;

    // The static type of that object, which can be derived from the type that declares the property.
    private ITypeSymbol? _instanceType;

    // The properties that the body reads instead of private fields.
    private IReadOnlyDictionary<ISymbol, IPropertySymbol>? _storageReplacements;

    public IReadOnlyList<(Location Location, IPropertySymbol Property)> OpaqueProperties => _context.OpaqueProperties;

    // The property of an adapted type with the same name can be stored.
    private bool CanInlineProperties => CurrentTarget == GenerationTarget.Expression && options.AdaptedSource is null;

    /// <summary>Returns the body of a calculated property, or null when the property stays as it is.</summary>
    private ExpressionSyntax? TryInlineProperty(ExpressionSyntax node, IPropertySymbol property, ExpressionSyntax receiver, ITypeSymbol? receiverType, bool isSource)
    {
        if (!CanInlineProperties || !ComputedProperty.IsComputed(property, model.Compilation)) return null;

        if (catalog.TryGetProperty(property, out var mapping) &&
            PropertyStorage.FindReplacements(property.ContainingType, mapping.Body, mapping.SemanticModel, _context.OutputType) is { } replacements)
        {
            var uses = ComputedProperty.CountInstanceUses(mapping.Body, mapping.SemanticModel);
            if (uses > 1 && (!NullConditionalAnalyzer.CanSafelyRepeat(receiver) ||
                             receiver.DescendantNodesAndSelf().Any(static part => part is InvocationExpressionSyntax)))
                return null;
            if (ComputedProperty.NeedsDeclaringType(mapping.Body, mapping.SemanticModel, receiverType, property.ContainingType, replacements))
            {
                receiver = ParenthesizedExpression(CastExpression(ParseTypeName(TypeName(property.ContainingType)), ParenthesizedExpression(receiver)));
                receiverType = property.ContainingType;
            }
            if (TryExpandBody(mapping, mapping.MethodSymbol, null, out var body, includeUntyped: true,
                    instance: ParenthesizeCompositeExpression(receiver), instanceType: receiverType, storageReplacements: replacements))
            {
                body = node.Parent is AssignmentExpressionSyntax or ArgumentSyntax or ArrowExpressionClauseSyntax or ReturnStatementSyntax or
                    LambdaExpressionSyntax or EqualsValueClauseSyntax || body is IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax or ElementAccessExpressionSyntax or
                    LiteralExpressionSyntax or InterpolatedStringExpressionSyntax or ObjectCreationExpressionSyntax or ParenthesizedExpressionSyntax
                        ? body
                        : ParenthesizedExpression(body);
                return body.WithTriviaFrom(node);
            }
        }

        if (isSource && IsSourceObject(property.ContainingType) && !InliningOptOut.SuppressesWarning(property)) _context.OpaqueProperties.Add((node.GetLocation(), property));
        return null;
    }

    private ExpressionSyntax RewriteInstanceMember(SimpleNameSyntax node, ISymbol member)
    {
        if (_storageReplacements is not null && _storageReplacements.TryGetValue(member, out var replacement))
            return ReadProperty(_instance!, replacement).WithTriviaFrom(node);
        if (member is IPropertySymbol property && TryInlineProperty(node, property, _instance!, _instanceType, isSource: true) is { } body)
            return body;
        ReportInaccessible(member);
        return MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, _instance!, node.WithoutTrivia()).WithTriviaFrom(node);
    }

    private static MemberAccessExpressionSyntax ReadProperty(ExpressionSyntax receiver, IPropertySymbol property) =>
        MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver, IdentifierName(IdentifierNames.Token(property.Name)));

    public override SyntaxNode? VisitThisExpression(ThisExpressionSyntax node) =>
        _instance?.WithTriviaFrom(node) ?? base.VisitThisExpression(node);
}
