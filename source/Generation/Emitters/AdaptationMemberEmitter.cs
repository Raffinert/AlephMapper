#nullable enable

using AlephMapper.Adaptation;
using AlephMapper.Diagnostics;
using AlephMapper.Helpers;
using AlephMapper.Models;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.Generation.Emitters;

internal static class AdaptationMemberEmitter
{
    public static void Emit(MappingMethodDetails details, MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        if (mapping.MethodSymbol.TypeParameters.Length != 0)
        {
            foreach (var adaptation in mapping.Adaptations)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.AdaptGenericMethodUnsupported,
                    GetLocation(mapping, adaptation),
                    mapping.MethodSymbol.Name));
            }

            return;
        }

        var adaptationPairs = new HashSet<MethodSignature>();
        foreach (var adaptation in mapping.Adaptations)
        {
            var generateMap = (adaptation.Generation & AdaptGeneration.Map) == AdaptGeneration.Map;
            var generateExpression = (adaptation.Generation & AdaptGeneration.Expression) == AdaptGeneration.Expression;
            var generateUpdate = (adaptation.Generation & AdaptGeneration.Update) == AdaptGeneration.Update;
            if (generateExpression && string.IsNullOrWhiteSpace(adaptation.GeneratedName))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.AdaptExpressionWithoutName,
                    GetLocation(mapping, adaptation),
                    mapping.MethodSymbol.Name));
                continue;
            }

            var adaptationName = string.IsNullOrWhiteSpace(adaptation.GeneratedName) ? mapping.Name : adaptation.GeneratedName!;
            var sourceTypeName = TypeDisplay.ForSymbol(adaptation.SourceType, NullableAnnotation.None, details.NullablePolicy);
            var destinationTypeName = TypeDisplay.ForSymbol(adaptation.DestinationType, NullableAnnotation.None, details.NullablePolicy);
            var additionalParametersWithNames = string.Join(", ", mapping.Parameters.Skip(1).Select(parameter =>
                $"{TypeDisplay.ForSymbol(parameter.Type, parameter.NullableAnnotation, details.NullablePolicy)} {parameter.Name}"));
            var adaptationParametersWithNames = sourceTypeName + " " + details.SourceName +
                (string.IsNullOrEmpty(additionalParametersWithNames) ? "" : ", " + additionalParametersWithNames);

            var pairSignature = MethodSignature.Build("", [adaptation.SourceType, adaptation.DestinationType]);
            if (!adaptationPairs.Add(pairSignature))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.AdaptDuplicatePair,
                    GetLocation(mapping, adaptation),
                    mapping.MethodSymbol.Name,
                    adaptation.SourceType.ToDisplayString(),
                    adaptation.DestinationType.ToDisplayString()));
                continue;
            }

            var inliner = new InliningResolver(mapping.SemanticModel, context.MappingsByMethod, false, adaptation.MapNullStrategy, details.NullablePolicy, context: CreateContext(mapping, adaptation));
            var inlinedBody = ((ExpressionSyntax)inliner.Visit(mapping.BodyExpression)!)
                .WithoutLeadingTrivia()
                .WithoutTrailingTrivia();
            context.AddUsings(inliner.UsingDirectives.Concat(mapping.UsingDirectives));
            if (inliner.UnsupportedExtensions.FirstOrDefault() is var unsupportedExtension && unsupportedExtension.Member is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UnsupportedExtensionMember,
                    unsupportedExtension.Member.Locations.FirstOrDefault(), unsupportedExtension.Member.Name, unsupportedExtension.Reason));
                continue;
            }

            if (inliner.CircularReferences.Any())
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.AdaptCircularHelper,
                    mapping.MethodSymbol.Locations.FirstOrDefault(),
                    mapping.MethodSymbol.Name));
                continue;
            }

            // Update-only adaptations use the ordinary C# body below, not the lowered
            // expression. A non-exhaustive switch is valid there and must retain its throw.
            if ((generateMap || generateExpression) &&
                inliner.UnsupportedSwitchPatterns.FirstOrDefault() is { } unsupportedSwitch)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.UnsupportedSwitchPattern,
                    unsupportedSwitch.Location, mapping.MethodSymbol.Name, unsupportedSwitch.Text));
                continue;
            }

            if ((generateMap || generateExpression) &&
                inliner.UnsafeConditionalReceivers.FirstOrDefault() is { } unsafeReceiver)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.UnsafeNullConditionalReceiver,
                    unsafeReceiver.Location,
                    mapping.MethodSymbol.Name,
                    unsafeReceiver.Expression.ToString()));
                continue;
            }

            if (generateExpression &&
                inliner.UnsupportedNullConditionals.FirstOrDefault() is { } unsupportedConditional)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.UnsupportedNullConditionalExpression,
                    unsupportedConditional.Location,
                    mapping.MethodSymbol.Name,
                    unsupportedConditional.Expression.ToString()));
                continue;
            }

            if (!AdaptationValidator.Validate(context, mapping, adaptation, inlinedBody))
            {
                continue;
            }

            var adaptedBody = AdaptedDestinationRewriter.Rewrite(
                mapping.BodyExpression,
                inlinedBody,
                mapping.SemanticModel,
                mapping.ReturnType,
                destinationTypeName,
                adaptation.DestinationType,
                details.NullablePolicy);
            var adaptedBodyText = PrettyPrinter.Print(adaptedBody, 2);
            var adaptedExpressionText = adaptedBodyText;
            if (generateExpression && adaptation.ExpressionNullStrategy != adaptation.MapNullStrategy)
            {
                // Without an explicit policy only the expression rewrites null-conditionals, so it needs its own
                // body, and a receiver that cannot be rewritten must not remove the other companions.
                var expressionInliner = new InliningResolver(mapping.SemanticModel, context.MappingsByMethod, false, adaptation.ExpressionNullStrategy, details.NullablePolicy, context: CreateContext(mapping, adaptation));
                var inlinedExpressionBody = ((ExpressionSyntax)expressionInliner.Visit(mapping.BodyExpression)!)
                    .WithoutLeadingTrivia()
                    .WithoutTrailingTrivia();
                if (expressionInliner.UnsafeConditionalReceivers.FirstOrDefault() is { } unsafeExpressionReceiver)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.UnsafeNullConditionalReceiver,
                        unsafeExpressionReceiver.Location,
                        mapping.MethodSymbol.Name,
                        unsafeExpressionReceiver.Expression.ToString()));
                    generateExpression = false;
                }
                else
                {
                    adaptedExpressionText = PrettyPrinter.Print(AdaptedDestinationRewriter.Rewrite(
                        mapping.BodyExpression,
                        inlinedExpressionBody,
                        mapping.SemanticModel,
                        mapping.ReturnType,
                        destinationTypeName,
                        adaptation.DestinationType,
                        details.NullablePolicy), 2);
                }
            }

            var adaptationParameterTypes = new[] { adaptation.SourceType }.Concat(mapping.Parameters.Skip(1).Select(p => p.Type)).ToArray();
            var mapSignature = MethodSignature.Build(adaptationName, adaptationParameterTypes);
            var updateParameterTypes = adaptationParameterTypes.Append(adaptation.DestinationType).ToArray();
            var updateSignature = MethodSignature.Build(adaptationName, updateParameterTypes);
            var expressionName = adaptationName + "Expression";
            var expressionSignature = MethodSignature.Build(expressionName, mapping.Parameters.Skip(1).Select(p => p.Type));
            var signatures = new List<MethodSignature>();
            if (generateMap) signatures.Add(mapSignature);
            if (generateExpression) signatures.Add(expressionSignature);
            if (generateUpdate) signatures.Add(updateSignature);
            if (!context.MemberSignatures.TryReserve(signatures, out var conflict))
            {
                context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.AdaptNameConflict,
                    GetLocation(mapping, adaptation), mapping.Name, conflict));
                continue;
            }

            if (generateMap)
            {

                EmitMapMember(details, adaptationName, destinationTypeName, adaptationParametersWithNames, adaptedBodyText, context);
            }

            if (generateExpression)
            {

                var functionArguments = string.Join(", ", new[] { sourceTypeName, destinationTypeName });
                EmitExpressionMember(details, expressionName, functionArguments, adaptedExpressionText, context);
            }

            if (generateUpdate)
            {
                if (adaptation.DestinationType.IsValueType)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.UpdatableValueTypeReturn,
                        GetLocation(mapping, adaptation),
                        adaptationName,
                        adaptation.DestinationType.ToDisplayString()));
                    continue;
                }

                var updateInliner = new InliningResolver(mapping.SemanticModel, context.MappingsByMethod, true, NullConditionalRewrite.None, details.NullablePolicy);
                var inlinedUpdateBody = (ExpressionSyntax)updateInliner.Visit(mapping.BodyExpression)!.WithoutTrivia();
                context.AddUsings(updateInliner.UsingDirectives.Concat(mapping.UsingDirectives));
                if (updateInliner.CircularReferences.Any())
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        DiagnosticDescriptors.UpdatableCircularReferences,
                        GetLocation(mapping, adaptation),
                        adaptationName));
                    continue;
                }

                var adaptedUpdateBody = AdaptedDestinationRewriter.Rewrite(
                    mapping.BodyExpression,
                    inlinedUpdateBody,
                    mapping.SemanticModel,
                    mapping.ReturnType,
                    destinationTypeName,
                    adaptation.DestinationType,
                    details.NullablePolicy);
                var lines = new List<string>();
                if (!EmitHelpers.TryBuildUpdateAssignmentsWithInlining(
                        adaptedUpdateBody,
                        "dest",
                        adaptation.DestinationType,
                        adaptation.SourceType,
                        mapping.Parameters.Select(parameter => parameter.Name).ToArray(),
                        mapping.CollectionPolicy,
                        details.NullablePolicy,
                        lines,
                        out var failureReason))
                {
                    if (failureReason != null)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            DiagnosticDescriptors.UpdatableNotUpdatableInPlace,
                            GetLocation(mapping, adaptation),
                            adaptationName,
                            failureReason));
                    }

                    continue;
                }

                EmitUpdateMember(
                    details,
                    adaptationName,
                    adaptationParametersWithNames,
                    destinationTypeName,
                    lines,
                    context);
            }
        }
    }

    private static InliningContext CreateContext(MappingAnalysis mapping, AdaptationAnalysis adaptation) =>
        new() { AdaptedSource = (mapping.Parameters[0], adaptation.SourceType) };

    private static void EmitMapMember(
        MappingMethodDetails details,
        string adaptationName,
        string destinationTypeName,
        string parametersWithNames,
        string adaptedBodyText,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted mapping method for <see cref=\"{details.Mapping.Name}({details.MethodParameterList})\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine($"    public static {destinationTypeName} {adaptationName}({parametersWithNames}) =>");
            members.AppendLine("        " + adaptedBodyText + ";");
        });
    }

    private static void EmitExpressionMember(
        MappingMethodDetails details,
        string expressionName,
        string functionArguments,
        string adaptedBodyText,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted expression companion for <see cref=\"{details.Mapping.Name}({details.MethodParameterList})\"/>.");
            members.AppendLine("    /// </summary>");
            var expressionMethodParameters = string.IsNullOrEmpty(details.ExtraExpressionParameterListWithNames)
                ? "()"
                : "(" + details.ExtraExpressionParameterListWithNames + ")";
            members.AppendLine("    public static global::System.Linq.Expressions.Expression<global::System.Func<" + functionArguments + ">> " + expressionName + expressionMethodParameters + " =>");
            members.Append("        " + details.ProjectionLambdaParameter + " => ");
            members.AppendLine(adaptedBodyText + ";");
        });
    }

    private static void EmitUpdateMember(
        MappingMethodDetails details,
        string adaptationName,
        string parametersWithNames,
        string destinationTypeName,
        IEnumerable<string> lines,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted update method for <see cref=\"{details.Mapping.Name}({details.MethodParameterList})\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine($"    public static {destinationTypeName} {adaptationName}({parametersWithNames}, {destinationTypeName} dest)");
            members.AppendLine("    {");
            foreach (var line in lines)
            {
                members.AppendLine("        " + line);
            }
            members.AppendLine("    }");
        });
    }

    private static Location? GetLocation(MappingAnalysis mapping, AdaptationAnalysis adaptation)
    {
        return adaptation.Location?.ToLocation() ??
               mapping.MethodSymbol.Locations.FirstOrDefault();
    }
}
