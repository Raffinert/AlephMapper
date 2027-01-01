#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AlephMapper.Helpers;

/// <summary>Reads <see cref="NotInlinedAttribute"/>, also from a compiled project, which has its own copy of it.</summary>
internal static class InliningOptOut
{
    /// <summary>Whether the member must stay a call or a read in the generated code.</summary>
    public static bool IsNotInlined(ISymbol member) => Find(member) is not null;

    /// <summary>Whether the member may receive a whole object without a warning.</summary>
    public static bool SuppressesWarning(ISymbol member) =>
        Find(member)?.NamedArguments.Any(static argument =>
            argument is { Key: nameof(NotInlinedAttribute.SuppressFullLoadWarning), Value.Value: true }) == true;

    private static AttributeData? Find(ISymbol member) => GetAttributes(member)
        .FirstOrDefault(static attribute => attribute.AttributeClass?.ToDisplayString() == typeof(NotInlinedAttribute).FullName);

    // The generator looks up a property by its getter, and the attribute can be on either of them.
    private static IEnumerable<AttributeData> GetAttributes(ISymbol member) =>
        member is IMethodSymbol { AssociatedSymbol: IPropertySymbol property } ? GetAttributes(property)
        : member is IPropertySymbol { GetMethod: { } getter } ? member.GetAttributes().Concat(getter.GetAttributes())
        : ((member as IMethodSymbol)?.ReducedFrom ?? member).GetAttributes();
}
