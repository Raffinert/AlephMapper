#nullable enable

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AlephMapper.Helpers;

/// <summary>Writes the names of symbols as C# identifiers. The name of a symbol declared as <c>@event</c> is <c>event</c>.</summary>
internal static class IdentifierNames
{
    /// <summary>Adds <c>@</c> to a name that is a keyword.</summary>
    public static string Escape(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    /// <summary>Adds <c>@</c> to a type name that is a keyword or, like <c>record</c>, only means a type when escaped.</summary>
    public static string EscapeType(string name) =>
        SyntaxFacts.GetContextualKeywordKind(name) == SyntaxKind.None ? Escape(name) : "@" + name;

    /// <summary>Creates an identifier token with the text that <see cref="Escape"/> returns.</summary>
    public static SyntaxToken Token(string name) =>
        SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None
            ? SyntaxFactory.Identifier(name)
            : SyntaxFactory.VerbatimIdentifier(default, name, name, default);
}
