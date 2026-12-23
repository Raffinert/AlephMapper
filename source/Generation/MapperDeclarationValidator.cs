#nullable enable

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.Generation;

internal static class MapperDeclarationValidator
{
    public const string RequiredDeclaration = "the mapper and every enclosing type must be a partial class, record, or struct";
    public const string RequiredStaticMethod = "a mapping method must be static";

    /// <summary>
    /// Returns the declaration when it can contain classic mapping methods. Interfaces and
    /// extension blocks, which are type declarations too, cannot.
    /// </summary>
    public static TypeDeclarationSyntax? AsMapperDeclaration(SyntaxNode? node) =>
        node is ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax
            ? (TypeDeclarationSyntax)node
            : null;

    public static bool IsEligible(INamedTypeSymbol mapper)
    {
        for (var type = mapper; type is not null; type = type.ContainingType)
        {
            if (!IsPartialMapperDeclaration(type)) return false;
        }
        return true;
    }

    private static bool IsPartialMapperDeclaration(INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length > 0 && type.DeclaringSyntaxReferences.All(reference =>
            AsMapperDeclaration(reference.GetSyntax()) is { } declaration &&
            declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
}
