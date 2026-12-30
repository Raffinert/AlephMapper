#nullable enable

using Microsoft.CodeAnalysis;

namespace AlephMapper.Models;

internal static class NullConditionalRewriteExtensions
{
    /// <summary>
    /// Replaces a missing policy or <see cref="NullConditionalRewrite.Auto"/> with the policy for the return type.
    /// </summary>
    public static NullConditionalRewrite ResolveFor(this NullConditionalRewrite? policy, ITypeSymbol returnType) =>
        policy is { } value and not NullConditionalRewrite.Auto
            ? value
            : returnType.SpecialType == SpecialType.System_Boolean
                ? NullConditionalRewrite.Ignore
                : NullConditionalRewrite.Rewrite;
}
