#nullable enable

using Microsoft.CodeAnalysis;
using System.Linq;

namespace AlephMapper.Generation;

/// <summary>
/// Resolves the <c>Name</c> of <c>[Projectable]</c> and <c>[Adapt]</c>. Its placeholders are positional or named:
/// <c>{0}</c> or <c>{Name}</c> is the mapping, <c>{1}</c> or <c>{Source}</c> is the source type, and <c>{2}</c> or
/// <c>{Destination}</c> is the result type.
/// </summary>
internal static class GeneratedName
{
    public const string DefaultExpression = "{0}Expression";

    private static readonly string[] Placeholders = ["{0}", "{Name}", "{1}", "{Source}", "{2}", "{Destination}"];

    /// <summary>Returns whether different mappings can get different names.</summary>
    public static bool HasPlaceholder(string name) => Placeholders.Any(name.Contains);

    // Other braces are kept, so a mistake in the placeholder is reported as an invalid name.
    public static string Resolve(string name, string mappingName, ITypeSymbol source, ITypeSymbol destination)
    {
        string[] values = [mappingName, TypeName(source), TypeName(destination)];
        for (var index = 0; index < Placeholders.Length; index++)
        {
            name = name.Replace(Placeholders[index], values[index / 2]);
        }

        return name;
    }

    /// <summary>
    /// Returns a name that can be a part of an identifier: <c>User</c>, <c>Int32</c>, <c>UserArray</c>, <c>ListOfUser</c> or
    /// <c>DictionaryOfStringAndUser</c>.
    /// </summary>
    private static string TypeName(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => TypeName(array.ElementType) + "Array",
        INamedTypeSymbol { IsTupleType: true } tuple => OfTypes("Tuple", tuple.TupleElements.Select(element => element.Type).ToArray()),
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
            "Nullable" + TypeName(nullable.TypeArguments[0]),
        INamedTypeSymbol { TypeArguments.Length: > 0 } generic => OfTypes(generic.Name, generic.TypeArguments.ToArray()),
        { Name.Length: > 0 } => type.Name,
        _ => "Object"
    };

    private static string OfTypes(string name, ITypeSymbol[] types) => name + "Of" + string.Join("And", types.Select(TypeName));
}
