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
            EmitAdaptation(details, adaptation, adaptationPairs, context);
        }
    }

    private static void EmitAdaptation(
        MappingMethodDetails details,
        AdaptationAnalysis adaptation,
        HashSet<MethodSignature> adaptationPairs,
        MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        var generateMap = (adaptation.Generation & AdaptGeneration.Map) == AdaptGeneration.Map;
        var generateExpression = (adaptation.Generation & AdaptGeneration.Expression) == AdaptGeneration.Expression;
        var generateUpdate = (adaptation.Generation & AdaptGeneration.Update) == AdaptGeneration.Update;
        if (generateExpression && string.IsNullOrWhiteSpace(adaptation.GeneratedName))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.AdaptExpressionWithoutName,
                GetLocation(mapping, adaptation),
                mapping.MethodSymbol.Name));
            return;
        }

        // The generated members are overloads: each of them has a different number of parameters.
        var name = string.IsNullOrWhiteSpace(adaptation.GeneratedName)
            ? mapping.Name
            : GeneratedName.Resolve(adaptation.GeneratedName!, mapping.Name, adaptation.SourceType, adaptation.DestinationType);
        if (CompanionDiagnostics.FindInvalidName(name, mapping, GetLocation(mapping, adaptation)) is { } invalidName)
        {
            context.ReportDiagnostic(invalidName);
            return;
        }

        if (!adaptationPairs.Add(MethodSignature.Build("", [adaptation.SourceType, adaptation.DestinationType])))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.AdaptDuplicatePair,
                GetLocation(mapping, adaptation),
                mapping.MethodSymbol.Name,
                adaptation.SourceType.ToDisplayString(),
                adaptation.DestinationType.ToDisplayString()));
            return;
        }

        // The method body is also inlined for update-only adaptations, because it finds unsupported helpers.
        // Their update method uses the ordinary C# body, so problems with lowering do not affect them.
        var methodInliner = CreateInliner(details, adaptation, GenerationTarget.Method, context);
        var methodBody = Inline(methodInliner, mapping, context);
        var problem = CompanionDiagnostics.FindHelperProblem(methodInliner, mapping, DiagnosticDescriptors.AdaptCircularHelper) ??
                      (generateMap || generateExpression ? CompanionDiagnostics.FindLoweringProblem(methodInliner, mapping) : null) ??
                      (generateExpression ? CompanionDiagnostics.FindPreservedNullConditional(methodInliner, mapping) : null);
        if (problem is not null)
        {
            context.ReportDiagnostic(problem);
            return;
        }

        if (!AdaptationValidator.Validate(context, mapping, adaptation, methodBody))
        {
            return;
        }

        ExpressionSyntax? expressionBody = null;
        if (generateExpression)
        {
            var expressionInliner = CreateInliner(details, adaptation, GenerationTarget.Expression, context);
            expressionBody = Inline(expressionInliner, mapping, context);

            // A receiver that cannot be repeated in the expression must not remove the other companions.
            if (CompanionDiagnostics.FindLoweringProblem(expressionInliner, mapping) is { } expressionProblem)
            {
                context.ReportDiagnostic(expressionProblem);
                generateExpression = false;
            }
        }

        if (!TryReserveSignatures(mapping, adaptation, name, generateMap, generateExpression, generateUpdate, context))
        {
            return;
        }

        context.SuppressedDiagnostics.AddAdaptedType(adaptation.SourceType, methodBody);
        context.SuppressedDiagnostics.AddAdaptedType(adaptation.DestinationType, methodBody);
        var sourceTypeName = TypeDisplay.ForSymbol(adaptation.SourceType, NullableAnnotation.None, details.NullablePolicy);
        var destinationTypeName = TypeDisplay.ForSymbol(adaptation.DestinationType, NullableAnnotation.None, details.NullablePolicy);
        var parametersWithNames = string.Join(", ", new[] { sourceTypeName + " " + details.SourceName }.Concat(
            mapping.Parameters.Skip(1).Select(parameter =>
                $"{TypeDisplay.ForSymbol(parameter.Type, parameter.NullableAnnotation, details.NullablePolicy)} {parameter.Name}")));

        var accessModifier = CompanionAccessibility.GetModifier(mapping.ContainingType, mapping.MemberSymbol,
            mapping.Parameters.Skip(1).Select(parameter => parameter.Type).Concat([adaptation.SourceType, adaptation.DestinationType]));

        if (generateMap)
        {
            var body = PrettyPrinter.Print(RewriteDestination(details, adaptation, methodBody, destinationTypeName), 2);
            EmitMapMember(details, accessModifier, name, destinationTypeName, parametersWithNames, body, context);
        }

        if (generateExpression)
        {
            var body = PrettyPrinter.Print(RewriteDestination(details, adaptation, expressionBody!, destinationTypeName), 2);
            EmitExpressionMember(details, accessModifier, name, sourceTypeName + ", " + destinationTypeName, body, context);
        }

        if (generateUpdate)
        {
            EmitUpdate(details, adaptation, accessModifier, name, parametersWithNames, destinationTypeName, context);
        }
    }

    private static bool TryReserveSignatures(
        MappingAnalysis mapping,
        AdaptationAnalysis adaptation,
        string name,
        bool generateMap,
        bool generateExpression,
        bool generateUpdate,
        MapperGenerationContext context)
    {
        var extraParameterTypes = mapping.Parameters.Skip(1).Select(parameter => parameter.Type).ToArray();
        var parameterTypes = new[] { adaptation.SourceType }.Concat(extraParameterTypes).ToArray();
        var signatures = new List<MethodSignature>();
        if (generateMap) signatures.Add(MethodSignature.Build(name, parameterTypes));
        if (generateExpression) signatures.Add(MethodSignature.Build(name, extraParameterTypes));
        if (generateUpdate) signatures.Add(MethodSignature.Build(name, parameterTypes.Append(adaptation.DestinationType)));
        if (context.MemberSignatures.TryReserve(signatures, out var conflict))
        {
            return true;
        }

        context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.AdaptNameConflict,
            GetLocation(mapping, adaptation), mapping.Name, conflict));
        return false;
    }

    private static void EmitUpdate(
        MappingMethodDetails details,
        AdaptationAnalysis adaptation,
        string accessModifier,
        string name,
        string parametersWithNames,
        string destinationTypeName,
        MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        if (adaptation.DestinationType.IsValueType)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.UpdatableValueTypeReturn,
                GetLocation(mapping, adaptation),
                name,
                adaptation.DestinationType.ToDisplayString()));
            return;
        }

        var inliner = CreateInliner(details, adaptation, GenerationTarget.Update, context);
        var body = Inline(inliner, mapping, context);
        if (inliner.CircularReferences.Any())
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.UpdatableCircularReferences,
                GetLocation(mapping, adaptation),
                name));
            return;
        }

        if (CompanionDiagnostics.FindInaccessibleMember(inliner, mapping) is { } inaccessible)
        {
            context.ReportDiagnostic(inaccessible);
            return;
        }

        var lines = new List<string>();
        if (!EmitHelpers.TryBuildUpdateAssignmentsWithInlining(
                RewriteDestination(details, adaptation, body, destinationTypeName),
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
                    name,
                    failureReason));
            }

            return;
        }

        EmitUpdateMember(details, accessModifier, name, parametersWithNames, destinationTypeName, lines, context);
    }

    private static InliningResolver CreateInliner(
        MappingMethodDetails details, AdaptationAnalysis adaptation, GenerationTarget target, MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        var nullPolicy = target == GenerationTarget.Update ? NullConditionalRewrite.None : adaptation.NullStrategy;
        return new InliningResolver(mapping.SemanticModel, context.MappingsByMethod,
            new InliningOptions(target, nullPolicy, adaptation.DestinationType, details.NullablePolicy)
            {
                AdaptedSource = (mapping.Parameters[0], adaptation.SourceType)
            });
    }

    private static ExpressionSyntax Inline(InliningResolver inliner, MappingAnalysis mapping, MapperGenerationContext context)
    {
        var body = ((ExpressionSyntax)inliner.Visit(mapping.BodyExpression)!).WithoutTrivia();
        context.AddInlinedCode(mapping, inliner);
        return body;
    }

    private static ExpressionSyntax RewriteDestination(
        MappingMethodDetails details, AdaptationAnalysis adaptation, ExpressionSyntax body, string destinationTypeName) =>
        AdaptedDestinationRewriter.Rewrite(
            details.Mapping.BodyExpression,
            body,
            details.Mapping.SemanticModel,
            details.Mapping.ReturnType,
            destinationTypeName,
            adaptation.DestinationType,
            details.NullablePolicy);

    private static void EmitMapMember(
        MappingMethodDetails details,
        string accessModifier,
        string adaptationName,
        string destinationTypeName,
        string parametersWithNames,
        string adaptedBodyText,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted mapping method for <see cref=\"{details.DocumentationReference}\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine($"    {accessModifier} static {destinationTypeName} {adaptationName}({parametersWithNames}) =>");
            members.AppendLine("        " + adaptedBodyText + ";");
        });
    }

    private static void EmitExpressionMember(
        MappingMethodDetails details,
        string accessModifier,
        string expressionName,
        string functionArguments,
        string adaptedBodyText,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted expression companion for <see cref=\"{details.DocumentationReference}\"/>.");
            members.AppendLine("    /// </summary>");
            var expressionMethodParameters = string.IsNullOrEmpty(details.ExtraExpressionParameterListWithNames)
                ? "()"
                : "(" + details.ExtraExpressionParameterListWithNames + ")";
            members.AppendLine("    " + accessModifier + " static global::System.Linq.Expressions.Expression<global::System.Func<" + functionArguments + ">> " + expressionName + expressionMethodParameters + " =>");
            members.Append("        " + details.ProjectionLambdaParameter + " => ");
            members.AppendLine(adaptedBodyText + ";");
        });
    }

    private static void EmitUpdateMember(
        MappingMethodDetails details,
        string accessModifier,
        string adaptationName,
        string parametersWithNames,
        string destinationTypeName,
        IEnumerable<string> lines,
        MapperGenerationContext context)
    {
        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated adapted update method for <see cref=\"{details.DocumentationReference}\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine($"    {accessModifier} static {destinationTypeName} {adaptationName}({parametersWithNames}, {destinationTypeName} dest)");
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
