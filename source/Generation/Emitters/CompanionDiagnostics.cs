#nullable enable

using AlephMapper.Diagnostics;
using AlephMapper.Models;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Linq;

namespace AlephMapper.Generation.Emitters;

/// <summary>Finds the problems that prevent a companion from being generated. Each method returns the first problem.</summary>
internal static class CompanionDiagnostics
{
    /// <summary>Finds a requested name that cannot be used for a method of the mapper.</summary>
    public static Diagnostic? FindInvalidName(string name, MappingAnalysis mapping, Location? location)
    {
        var reason = !SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            ? $"'{name}' is not a valid method name"
            : name == mapping.ContainingType.Name
                ? $"'{name}' is the name of the containing type"
                : null;
        return reason is null
            ? null
            : Diagnostic.Create(DiagnosticDescriptors.InvalidGeneratedName, location, mapping.Name, reason);
    }

    /// <summary>Finds a helper that cannot be inlined into any kind of member.</summary>
    public static Diagnostic? FindHelperProblem(
        InliningResolver inliner, MappingAnalysis mapping, DiagnosticDescriptor circularDescriptor)
    {
        if (inliner.UnsupportedExtensions.FirstOrDefault() is { Member: { } member, Reason: var reason })
        {
            return Diagnostic.Create(DiagnosticDescriptors.UnsupportedExtensionMember,
                member.Locations.FirstOrDefault(), member.Name, reason);
        }

        return inliner.CircularReferences.Any()
            ? Diagnostic.Create(circularDescriptor, mapping.MethodSymbol.Locations.FirstOrDefault(), mapping.MethodSymbol.Name)
            : FindBodyProblem(inliner, mapping);
    }

    /// <summary>
    /// Finds a member that the original code can use, but the generated code cannot, or a variable that cannot be
    /// replaced with its value.
    /// </summary>
    public static Diagnostic? FindBodyProblem(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.InaccessibleMembers.FirstOrDefault() is { } member
            ? Diagnostic.Create(DiagnosticDescriptors.InaccessibleInlinedMember, mapping.MemberSymbol.Locations.FirstOrDefault(),
                mapping.Name, member.ToDisplayString())
            : inliner.UnsupportedVariables.Count > 0
                ? Diagnostic.Create(DiagnosticDescriptors.UnsupportedMappingMethod, inliner.UnsupportedVariables[0].Location, mapping.Name,
                    $"the variable '{inliner.UnsupportedVariables[0].Name}' {inliner.UnsupportedVariables[0].Reason}")
                : null;

    /// <summary>Finds code that cannot be lowered without changing its behavior.</summary>
    public static Diagnostic? FindLoweringProblem(InliningResolver inliner, MappingAnalysis mapping)
    {
        if (inliner.UnsupportedSwitchPatterns.FirstOrDefault() is { } unsupportedSwitch)
        {
            return Diagnostic.Create(DiagnosticDescriptors.UnsupportedSwitchPattern,
                unsupportedSwitch.Location, mapping.MethodSymbol.Name, unsupportedSwitch.Text);
        }

        return inliner.UnsafeConditionalReceivers.FirstOrDefault() is { } unsafeReceiver
            ? Diagnostic.Create(DiagnosticDescriptors.UnsafeNullConditionalReceiver,
                unsafeReceiver.Location, mapping.MethodSymbol.Name, unsafeReceiver.Expression.ToString())
            : null;
    }

    /// <summary>Finds code that is valid in the mapping method, but not in an expression tree.</summary>
    public static Diagnostic? FindUnsupportedSyntax(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.UnsupportedSyntax.Count == 0
            ? null
            : Diagnostic.Create(DiagnosticDescriptors.UnsupportedExpressionTreeSyntax,
                inliner.UnsupportedSyntax[0].Location, mapping.Name, inliner.UnsupportedSyntax[0].Description);

    /// <summary>Finds a call that stays in an adapted mapping, but does not accept the adapted type.</summary>
    public static Diagnostic? FindIncompatibleCall(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.IncompatibleCalls.Count == 0
            ? null
            : Diagnostic.Create(DiagnosticDescriptors.AdaptRebindingFailed,
                inliner.IncompatibleCalls[0].Location, mapping.Name, inliner.IncompatibleCalls[0].Reason);

    /// <summary>Warns about calls in a generated expression that hide which members of the source are read.</summary>
    public static void ReportOpaqueCalls(InliningResolver inliner, MappingAnalysis mapping, MapperGenerationContext context)
    {
        // The rewriter can visit a call more than once.
        foreach (var call in inliner.OpaqueCalls.GroupBy(static call => call.Location).Select(static calls => calls.First()))
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OpaqueHelperCall, call.Location, mapping.Name,
                call.Method.ContainingType.Name + "." + call.Method.Name, call.ArgumentType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        ReportOpaqueProperties(inliner, mapping, context);
    }

    /// <summary>Warns about calculated properties in a generated expression.</summary>
    private static void ReportOpaqueProperties(InliningResolver inliner, MappingAnalysis mapping, MapperGenerationContext context)
    {
        foreach (var use in inliner.OpaqueProperties.GroupBy(static use => use.Location).Select(static uses => uses.First()))
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.OpaqueProperty, use.Location, mapping.Name,
                use.Property.ContainingType.Name + "." + use.Property.Name, use.Property.ContainingType.Name));
    }

    /// <summary>Finds a preserved <c>?.</c>, which an expression tree does not support.</summary>
    public static Diagnostic? FindPreservedNullConditional(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.UnsupportedNullConditionals.FirstOrDefault() is { } unsupportedConditional
            ? Diagnostic.Create(DiagnosticDescriptors.UnsupportedNullConditionalExpression,
                unsupportedConditional.Location, mapping.MethodSymbol.Name, unsupportedConditional.Expression.ToString())
            : null;
}
