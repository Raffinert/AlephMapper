#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;

namespace AlephMapper.SyntaxRewriters;

/// <summary>State shared by a single expansion tree. Lexical scopes stay on each visitor.</summary>
internal sealed class InliningContext
{
    public HashSet<IMethodSymbol> CallStack { get; } = new(SymbolEqualityComparer.Default);
    /// <summary>
    /// The largest code that replaces a call, a property or a variable. If every helper uses the previous one twice, the
    /// code doubles at each step, and a short mapping could stop the IDE.
    /// </summary>
    public const int MaxInlinedLength = 50_000;

    /// <summary>The largest number of calls and properties that are inlined into one of them.</summary>
    public const int MaxInlinedCalls = 500;

    /// <summary>The number of bodies that were inlined into the generated member.</summary>
    public int InlinedCallCount { get; set; }

    /// <summary>Helpers that are not inlined, because their code would be larger.</summary>
    public HashSet<IMethodSymbol> OversizedMethods { get; } = new(SymbolEqualityComparer.Default);

    private readonly List<IMethodSymbol> _inlinedOrder = [];
    public Dictionary<IMethodSymbol, MappingAnalysis> InlinedMethods { get; } = new(SymbolEqualityComparer.Default);
    public List<CircularReferenceInfo> CircularReferences { get; } = [];
    public List<UnsafeConditionalReceiverInfo> UnsafeConditionalReceivers { get; } = [];
    public List<UnsupportedNullConditionalInfo> UnsupportedNullConditionals { get; } = [];
    public List<UnsupportedSwitchPatternInfo> UnsupportedSwitchPatterns { get; } = [];
    public List<(ISymbol Member, string Reason)> UnsupportedExtensions { get; } = [];
    public List<ISymbol> InaccessibleMembers { get; } = [];

    /// <summary>Syntax that an expression tree cannot contain, with its description.</summary>
    public List<(Location Location, string Description)> UnsupportedSyntax { get; } = [];

    /// <summary>Variables of a block body whose value cannot be repeated, although the body uses them more than once.</summary>
    public List<(Location Location, string Name, string Reason)> UnsupportedVariables { get; } = [];

    /// <summary>Calls that stay in an expression and receive a whole object of the source.</summary>
    public List<OpaqueCallInfo> OpaqueCalls { get; } = [];

    /// <summary>Calculated properties of the source that stay in an expression.</summary>
    public List<(Location Location, IPropertySymbol Property)> OpaqueProperties { get; } = [];

    /// <summary>The names of the lambda parameters around the current node.</summary>
    public List<string> LambdaParameters { get; } = [];

    /// <summary>Calls that stay in an adapted mapping, but do not accept the adapted type, with the reason.</summary>
    public List<(Location Location, string Reason)> IncompatibleCalls { get; } = [];

    /// <summary>The identifiers that are already used in the generated member, or null before the first helper is inlined.</summary>
    public HashSet<string>? UsedNames { get; set; }

    public INamedTypeSymbol? OutputType { get; set; }

    /// <summary>The number of lambdas around the current node that are converted to expression trees.</summary>
    public int ExpressionLambdaDepth { get; set; }

    /// <summary>The number of type names that cannot be written, because a type argument is an anonymous type.</summary>
    public int UnnamedTypeCount { get; set; }

    /// <summary>The number of problems that prevent the generation of a companion.</summary>
    public int ProblemCount => CircularReferences.Count + UnsafeConditionalReceivers.Count + UnsupportedNullConditionals.Count +
                               UnsupportedSwitchPatterns.Count + UnsupportedExtensions.Count + InaccessibleMembers.Count + UnsupportedSyntax.Count + UnsupportedVariables.Count;

    public void AddInlinedMethod(IMethodSymbol method, MappingAnalysis mapping)
    {
        if (!InlinedMethods.ContainsKey(method)) _inlinedOrder.Add(method);
        InlinedMethods[method] = mapping;
    }

    /// <summary>Returns an action that removes the problems found after this call, for a body that is not used.</summary>
    public System.Action CreateRollback()
    {
        var (circular, receivers, conditionals, patterns, extensions, members, syntax, calls, incompatible, variables, properties) = (CircularReferences.Count, UnsafeConditionalReceivers.Count,
            UnsupportedNullConditionals.Count, UnsupportedSwitchPatterns.Count, UnsupportedExtensions.Count, InaccessibleMembers.Count, UnsupportedSyntax.Count, OpaqueCalls.Count, IncompatibleCalls.Count, UnsupportedVariables.Count, OpaqueProperties.Count);
        var inlined = _inlinedOrder.Count;
        return () =>
        {
            Truncate(CircularReferences, circular);
            Truncate(UnsafeConditionalReceivers, receivers);
            Truncate(UnsupportedNullConditionals, conditionals);
            Truncate(UnsupportedSwitchPatterns, patterns);
            Truncate(UnsupportedExtensions, extensions);
            Truncate(InaccessibleMembers, members);
            Truncate(UnsupportedSyntax, syntax);
            Truncate(OpaqueCalls, calls);
            Truncate(IncompatibleCalls, incompatible);
            Truncate(UnsupportedVariables, variables);
            Truncate(OpaqueProperties, properties);
            for (var index = inlined; index < _inlinedOrder.Count; index++) InlinedMethods.Remove(_inlinedOrder[index]);
            Truncate(_inlinedOrder, inlined);
        };

        static void Truncate<T>(List<T> list, int count) => list.RemoveRange(count, list.Count - count);
    }

    /// <summary>The number of pattern variables created for receivers that cannot be repeated.</summary>
    public int ReceiverVariableCount { get; set; }
}
