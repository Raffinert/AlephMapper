#nullable enable

using System.Linq;
using AlephMapper.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>Recognizes properties without storage, whose value is calculated from other properties of the object.</summary>
internal static class ComputedProperty
{
    /// <summary>
    /// Whether the property only calculates its value. A property that has a setter or reads a field is stored: EF Core
    /// maps it by its name.
    /// </summary>
    public static bool IsComputed(IPropertySymbol property) =>
        property is { IsStatic: false, IsIndexer: false, IsAbstract: false, SetMethod: null, GetMethod: not null, ContainingType.TypeKind: TypeKind.Class or TypeKind.Struct } &&
        property.DeclaringSyntaxReferences.FirstOrDefault()?.ReadSyntax() is PropertyDeclarationSyntax syntax &&
        (syntax.ExpressionBody is not null || syntax.AccessorList is { } accessors &&
            accessors.Accessors.Any(static accessor => accessor.ExpressionBody is not null || accessor.Body is not null)) &&
        !ReadsField(syntax, property.ContainingType);

    /// <summary>Whether the body of the property can replace the property of any object with this static type.</summary>
    public static bool CanInline(IPropertySymbol property, SyntaxNode body, SemanticModel model)
    {
        // A derived type can have another body.
        if (property.IsVirtual || property is { IsOverride: true, IsSealed: false, ContainingType.IsSealed: false }) return false;
        for (var type = property.ContainingType; type is not null; type = type.ContainingType)
            if (type.IsGenericType) return false;

        // The object can only be replaced where the body reads its properties or passes it as a value.
        return !body.DescendantNodesAndSelf().Any(node => node is BaseExpressionSyntax ||
            node is SimpleNameSyntax name && model.GetSymbolInfo(name).Symbol is IMethodSymbol or IEventSymbol && IsMemberOfInstance(name, model));
    }

    /// <summary>
    /// Whether the object must be converted to the type that declares the property. Otherwise the body would use a member
    /// with the same name in the derived type, or another overload of a method that receives the object.
    /// </summary>
    public static bool NeedsDeclaringType(SyntaxNode body, SemanticModel model, ITypeSymbol? type, INamedTypeSymbol declaringType)
    {
        while (type is ITypeParameterSymbol parameter)
            type = parameter.ConstraintTypes.FirstOrDefault(static constraint => constraint.TypeKind is TypeKind.Class or TypeKind.TypeParameter);
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } derived || SymbolEqualityComparer.Default.Equals(derived, declaringType)) return false;

        return body.DescendantNodesAndSelf().Any(node => node switch
        {
            ThisExpressionSyntax => !(node.Parent is MemberAccessExpressionSyntax access && model.GetSymbolInfo(access).Symbol is IPropertySymbol { IsStatic: false }),
            SimpleNameSyntax name when IsMemberOfInstance(name, model) => IsHidden(name.Identifier.ValueText),
            _ => false
        });

        bool IsHidden(string name)
        {
            for (var current = derived; current is not null && !SymbolEqualityComparer.Default.Equals(current, declaringType); current = current.BaseType)
                if (current.GetMembers(name).Any(static member => !member.IsOverride)) return true;
            return false;
        }
    }

    public static int CountInstanceUses(SyntaxNode body, SemanticModel model) => body.DescendantNodesAndSelf()
        .Where(node => node is ThisExpressionSyntax || node is SimpleNameSyntax name && IsImplicitMember(name, model.GetSymbolInfo(name).Symbol))
        .Sum(static node => node.Ancestors().Any(static ancestor => ancestor is AnonymousFunctionExpressionSyntax) ? 2 : 1);

    /// <summary>Whether the name is a member of <c>this</c>, which is not written.</summary>
    public static bool IsImplicitMember(SimpleNameSyntax name, ISymbol? symbol) =>
        symbol is { IsStatic: false } and (IPropertySymbol or IFieldSymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }) &&
        name.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Name != name,
            MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax or QualifiedNameSyntax => false,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left != name,
            _ => true
        };

    private static bool IsMemberOfInstance(SimpleNameSyntax name, SemanticModel model) =>
        name.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == name ||
        IsImplicitMember(name, model.GetSymbolInfo(name).Symbol);

    private static bool ReadsField(PropertyDeclarationSyntax syntax, INamedTypeSymbol type)
    {
        // The 'field' keyword is a token of this kind only in C# 14, and an ordinary name before.
        var names = syntax.DescendantTokens().Where(static token => token.IsKind(SyntaxKind.IdentifierToken) || token.IsKind(SyntaxKind.FieldKeyword))
            .Select(static token => token.ValueText).Distinct();
        return names.Any(name =>
        {
            if (name == "field") return true;
            for (var current = type; current is not null; current = current.BaseType)
                if (current.GetMembers(name).Any(static member => member is IFieldSymbol { IsStatic: false })) return true;
            return false;
        });
    }
}
