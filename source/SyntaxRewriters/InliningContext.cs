#nullable enable

using System.Collections.Generic;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;

namespace AlephMapper.SyntaxRewriters;

/// <summary>State shared by a single expansion tree. Lexical scopes stay on each visitor.</summary>
internal sealed class InliningContext
{
    public HashSet<IMethodSymbol> CallStack { get; } = new(SymbolEqualityComparer.Default);
    public Dictionary<IMethodSymbol, MappingAnalysis> InlinedMethods { get; } = new(SymbolEqualityComparer.Default);
    public List<CircularReferenceInfo> CircularReferences { get; } = [];
    public List<UnsafeConditionalReceiverInfo> UnsafeConditionalReceivers { get; } = [];
    public List<UnsupportedNullConditionalInfo> UnsupportedNullConditionals { get; } = [];
    public List<UnsupportedSwitchPatternInfo> UnsupportedSwitchPatterns { get; } = [];
    public List<(ISymbol Member, string Reason)> UnsupportedExtensions { get; } = [];
    public List<ISymbol> InaccessibleMembers { get; } = [];
    public INamedTypeSymbol? OutputType { get; set; }

    /// <summary>The number of lambdas around the current node that are converted to expression trees.</summary>
    public int ExpressionLambdaDepth { get; set; }

    /// <summary>The number of type names that cannot be written, because a type argument is an anonymous type.</summary>
    public int UnnamedTypeCount { get; set; }

    /// <summary>Returns an action that removes the problems found after this call, for a body that is not used.</summary>
    public System.Action CreateRollback()
    {
        var (circular, receivers, conditionals, patterns, extensions, members) = (CircularReferences.Count, UnsafeConditionalReceivers.Count,
            UnsupportedNullConditionals.Count, UnsupportedSwitchPatterns.Count, UnsupportedExtensions.Count, InaccessibleMembers.Count);
        return () =>
        {
            Truncate(CircularReferences, circular);
            Truncate(UnsafeConditionalReceivers, receivers);
            Truncate(UnsupportedNullConditionals, conditionals);
            Truncate(UnsupportedSwitchPatterns, patterns);
            Truncate(UnsupportedExtensions, extensions);
            Truncate(InaccessibleMembers, members);
        };

        static void Truncate<T>(List<T> list, int count) => list.RemoveRange(count, list.Count - count);
    }

    /// <summary>The number of pattern variables created for receivers that cannot be repeated.</summary>
    public int ReceiverVariableCount { get; set; }
}
