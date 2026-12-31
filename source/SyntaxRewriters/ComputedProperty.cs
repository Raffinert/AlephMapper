#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>Recognizes properties without storage, whose value is calculated from other properties of the object.</summary>
internal static class ComputedProperty
{
    /// <summary>
    /// Whether the property only calculates its value. EF Core maps a property that has a setter or is
    /// <see cref="PropertyStorage.IsStored">stored in a field</see> by its name.
    /// </summary>
    public static bool IsComputed(IPropertySymbol property, Compilation compilation) =>
        property is { IsStatic: false, IsIndexer: false, IsAbstract: false, SetMethod: null, GetMethod: not null, ContainingType.TypeKind: TypeKind.Class or TypeKind.Struct } &&
        PropertyStorage.GetDeclaration(property, compilation) is { } syntax &&
        (syntax.ExpressionBody is not null || syntax.AccessorList is { } accessors &&
            accessors.Accessors.Any(static accessor => accessor.ExpressionBody is not null || accessor.Body is not null)) &&
        !PropertyStorage.IsStored(property.OriginalDefinition, syntax, compilation);

    /// <summary>Whether the body of the property can replace the property of any object with this static type.</summary>
    public static bool CanInline(IPropertySymbol property, SyntaxNode body, SemanticModel model)
    {
        if (CanBeOverridden(property)) return false;
        for (var type = property.ContainingType; type is not null; type = type.ContainingType)
            if (type.IsGenericType) return false;

        // The object can only be replaced where the body reads its properties or passes it as a value.
        return !body.DescendantNodesAndSelf().Any(node => node is BaseExpressionSyntax ||
            node is SimpleNameSyntax name && model.GetSymbolInfo(name).Symbol is IMethodSymbol or IEventSymbol && IsMemberOfInstance(name, model));
    }

    /// <summary>Whether a derived type can have another body.</summary>
    public static bool CanBeOverridden(IPropertySymbol property) =>
        property.IsVirtual || property is { IsOverride: true, IsSealed: false, ContainingType.IsSealed: false };

    /// <summary>Whether the name means another member in the derived type than in the type that declares it.</summary>
    public static bool IsHidden(string name, INamedTypeSymbol derived, INamedTypeSymbol declaringType)
    {
        for (var current = derived; current is not null && !SymbolEqualityComparer.Default.Equals(current, declaringType); current = current.BaseType)
            if (current.GetMembers(name).Any(static member => !member.IsOverride)) return true;
        return false;
    }

    /// <summary>
    /// Whether the object must be converted to the type that declares the property. Otherwise the body would use a member
    /// with the same name in the derived type, or another overload of a method that receives the object.
    /// </summary>
    public static bool NeedsDeclaringType(SyntaxNode body, SemanticModel model, ITypeSymbol? type, INamedTypeSymbol declaringType,
        IReadOnlyDictionary<ISymbol, IPropertySymbol> replacements)
    {
        while (type is ITypeParameterSymbol parameter)
            type = parameter.ConstraintTypes.FirstOrDefault(static constraint => constraint.TypeKind is TypeKind.Class or TypeKind.TypeParameter);
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class } derived || SymbolEqualityComparer.Default.Equals(derived, declaringType)) return false;

        return body.DescendantNodesAndSelf().Any(node => node switch
        {
            ThisExpressionSyntax => !(node.Parent is MemberAccessExpressionSyntax access && model.GetSymbolInfo(access).Symbol is IPropertySymbol { IsStatic: false } or IFieldSymbol),
            SimpleNameSyntax name when IsMemberOfInstance(name, model) => IsHidden(
                model.GetSymbolInfo(name).Symbol is { } member && replacements.TryGetValue(member, out var property) ? property.Name : name.Identifier.ValueText, derived, declaringType),
            _ => false
        });
    }

    public static int CountInstanceUses(SyntaxNode body, SemanticModel model) => body.DescendantNodesAndSelf()
        .Where(node => node is ThisExpressionSyntax || node is SimpleNameSyntax name && IsImplicitMember(name, model.GetSymbolInfo(name).Symbol))
        .Sum(static node => node.Ancestors().Any(static ancestor => ancestor is AnonymousFunctionExpressionSyntax) ? 2 : 1);

    /// <summary>Whether the name is a member of <c>this</c>, which is not written.</summary>
    public static bool IsImplicitMember(SimpleNameSyntax name, ISymbol? symbol) =>
        (symbol is { IsStatic: false } and (IPropertySymbol or IFieldSymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }) ||
         PropertyStorage.IsCapturedParameter(symbol)) &&
        name.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Name != name,
            MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax or QualifiedNameSyntax => false,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left != name,
            _ => true
        };

    public static bool IsMemberOfInstance(SimpleNameSyntax name, SemanticModel model) =>
        name.Parent is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access && access.Name == name ||
        IsImplicitMember(name, model.GetSymbolInfo(name).Symbol);
}
