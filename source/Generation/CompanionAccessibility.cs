#nullable enable

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.Generation;

/// <summary>
/// Chooses the accessibility of generated members. They are public unless a type in their signature is less
/// accessible, because C# rejects such members with CS0050, CS0051 or CS0703.
/// </summary>
internal static class CompanionAccessibility
{
    public static string GetModifier(INamedTypeSymbol mapper, ISymbol mapping, IEnumerable<ITypeSymbol> signatureTypes)
    {
        var types = signatureTypes.ToArray();
        // The last resort before private is the accessibility of the mapping, which the compiler has already accepted
        // for its own signature. It matters for the protected types of a non-static mapper.
        var accessibility = new[] { Accessibility.Public, Accessibility.Internal, mapping.DeclaredAccessibility }
            .Where(candidate => types.All(type => IsAtLeastAsAccessible(type, candidate, mapper)))
            .DefaultIfEmpty(Accessibility.Private)
            .First();
        return SyntaxFacts.GetText(accessibility);
    }

    private static bool IsAtLeastAsAccessible(ITypeSymbol type, Accessibility member, INamedTypeSymbol mapper)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return IsAtLeastAsAccessible(array.ElementType, member, mapper);
            case IPointerTypeSymbol pointer:
                return IsAtLeastAsAccessible(pointer.PointedAtType, member, mapper);
            case INamedTypeSymbol named:
                for (var current = named; current is not null; current = current.ContainingType)
                {
                    if (!IsVisibleWhereverMemberIs(current, member, mapper) ||
                        !current.TypeArguments.All(argument => IsAtLeastAsAccessible(argument, member, mapper)))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return true;
        }
    }

    /// <summary>
    /// Checks only the declared accessibility of the type itself. A member is visible where all of its enclosing types
    /// are, so it is enough that one of these levels is as restrictive as the type.
    /// </summary>
    private static bool IsVisibleWhereverMemberIs(INamedTypeSymbol type, Accessibility member, INamedTypeSymbol mapper)
    {
        return type.DeclaredAccessibility switch
        {
            Accessibility.Private => AnyLevel(IsPrivateLevel),
            Accessibility.Internal => AnyLevel(IsInternalLevel),
            Accessibility.Protected => AnyLevel(IsProtectedLevel),
            Accessibility.ProtectedAndInternal => AnyLevel(IsInternalLevel) && AnyLevel(IsProtectedLevel),
            Accessibility.ProtectedOrInternal => AnyLevel((accessibility, container) =>
                IsInternalLevel(accessibility, container) || IsProtectedLevel(accessibility, container) ||
                (accessibility == Accessibility.ProtectedOrInternal && HasInternalAccess() && Inherits(container))),
            _ => true
        };

        bool AnyLevel(Func<Accessibility, INamedTypeSymbol?, bool> isAsRestrictive)
        {
            var accessibility = member;
            for (var container = mapper; ; container = container.ContainingType)
            {
                if (isAsRestrictive(accessibility, container)) return true;
                if (container is null) return false;
                accessibility = container.DeclaredAccessibility;
            }
        }

        bool IsPrivateLevel(Accessibility accessibility, INamedTypeSymbol? container) =>
            accessibility == Accessibility.Private && Enclosing(container).Any(enclosing =>
                SymbolEqualityComparer.Default.Equals(enclosing.OriginalDefinition, type.ContainingType?.OriginalDefinition));

        bool IsInternalLevel(Accessibility accessibility, INamedTypeSymbol? container) =>
            accessibility is Accessibility.Private or Accessibility.Internal or Accessibility.ProtectedAndInternal &&
            HasInternalAccess();

        bool IsProtectedLevel(Accessibility accessibility, INamedTypeSymbol? container) => accessibility switch
        {
            Accessibility.Private => Enclosing(container).Any(Inherits),
            Accessibility.Protected or Accessibility.ProtectedAndInternal => Inherits(container),
            _ => false
        };

        bool HasInternalAccess() =>
            SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, mapper.ContainingAssembly) ||
            type.ContainingAssembly.GivesAccessTo(mapper.ContainingAssembly);

        bool Inherits(INamedTypeSymbol? derived)
        {
            for (; derived is not null; derived = derived.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(derived.OriginalDefinition, type.ContainingType?.OriginalDefinition))
                    return true;
            }

            return false;
        }
    }

    private static IEnumerable<INamedTypeSymbol> Enclosing(INamedTypeSymbol? type)
    {
        for (; type is not null; type = type.ContainingType) yield return type;
    }
}
