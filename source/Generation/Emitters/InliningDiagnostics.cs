#nullable enable

using AlephMapper.Diagnostics;
using AlephMapper.Models;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using System.Linq;

namespace AlephMapper.Generation.Emitters;

/// <summary>Converts the problems found while inlining a body to diagnostics. Each method returns the first problem.</summary>
internal static class InliningDiagnostics
{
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
            : null;
    }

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

    /// <summary>Finds a preserved <c>?.</c>, which an expression tree does not support.</summary>
    public static Diagnostic? FindPreservedNullConditional(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.UnsupportedNullConditionals.FirstOrDefault() is { } unsupportedConditional
            ? Diagnostic.Create(DiagnosticDescriptors.UnsupportedNullConditionalExpression,
                unsupportedConditional.Location, mapping.MethodSymbol.Name, unsupportedConditional.Expression.ToString())
            : null;
}
