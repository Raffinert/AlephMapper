#nullable enable

using System.Linq;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.Generation;

internal static class MapperDeclarationValidator
{
    public const string RequiredDeclaration = "the mapper and every enclosing type must be a partial class, record, or struct";
    public const string FileLocalDeclaration = "the mapper is a 'file' type, which the generated file cannot extend; use 'internal' instead";
    public const string RequiredStaticMethod = "a mapping method must be static";
    public const string RequiredSourceParameter = "a mapping method must have a source parameter";
    public const string RequiredBody =
        "a mapping method must be a single expression, or contain only variables that are not changed, 'if' statements that end with 'return' or 'throw', and a final 'return'; it cannot be async";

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
        if (SymbolHelpers.IsFileLocal(mapper)) return false;
        for (var type = mapper; type is not null; type = type.ContainingType)
        {
            if (!IsPartialMapperDeclaration(type)) return false;
        }
        return true;
    }

    /// <summary>Explains why the mapper is not eligible.</summary>
    public static string IneligibleReason(INamedTypeSymbol mapper) =>
        SymbolHelpers.IsFileLocal(mapper) ? FileLocalDeclaration : RequiredDeclaration;

    private static bool IsPartialMapperDeclaration(INamedTypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length > 0 && type.DeclaringSyntaxReferences.All(reference =>
            AsMapperDeclaration(reference.ReadSyntax()) is { } declaration &&
            declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
}
