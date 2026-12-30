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
            : FindInaccessibleMember(inliner, mapping);
    }

    /// <summary>Finds a member that an inlined helper can use, but the mapper that inlines it cannot.</summary>
    public static Diagnostic? FindInaccessibleMember(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.InaccessibleMembers.FirstOrDefault() is { } member
            ? Diagnostic.Create(DiagnosticDescriptors.InaccessibleInlinedMember, mapping.MemberSymbol.Locations.FirstOrDefault(),
                mapping.Name, member.ToDisplayString(), mapping.ContainingType.ToDisplayString())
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

    /// <summary>Finds a preserved <c>?.</c>, which an expression tree does not support.</summary>
    public static Diagnostic? FindPreservedNullConditional(InliningResolver inliner, MappingAnalysis mapping) =>
        inliner.UnsupportedNullConditionals.FirstOrDefault() is { } unsupportedConditional
            ? Diagnostic.Create(DiagnosticDescriptors.UnsupportedNullConditionalExpression,
                unsupportedConditional.Location, mapping.MethodSymbol.Name, unsupportedConditional.Expression.ToString())
            : null;
}
