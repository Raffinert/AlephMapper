using AlephMapper.Diagnostics;
using AlephMapper.Helpers;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.Generation.Emitters;

internal static class UpdatableMemberEmitter
{
    public static void Emit(MappingMethodDetails details, MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        if (!mapping.IsUpdatable)
        {
            return;
        }

        var inliner = new InliningResolver(mapping.SemanticModel, context.MappingsByMethod,
            new InliningOptions(GenerationTarget.Update, NullConditionalRewrite.None, mapping.ReturnType, details.NullablePolicy));
        var inlinedBody = inliner.VisitBody(mapping).WithoutTrivia();
        context.AddInlinedCode(mapping, inliner);
        if (inliner.CircularReferences.Any())
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.UpdatableCircularReferences,
                mapping.MethodSymbol.Locations.FirstOrDefault(),
                mapping.MethodSymbol.Name));
            return;
        }

        if (CompanionDiagnostics.FindBodyProblem(inliner, mapping) is { } bodyProblem)
        {
            context.ReportDiagnostic(bodyProblem);
            return;
        }

        if (mapping.ReturnType.IsValueType)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                DiagnosticDescriptors.UpdatableValueTypeReturn,
                mapping.MethodSymbol.Locations.FirstOrDefault(),
                mapping.MethodSymbol.Name,
                mapping.ReturnType.ToDisplayString()));
            return;
        }

        // A name on the class applies to all mappings, but a name on the method must be a member that the mapping or its
        // helpers set. The members of nested objects are not searched, because only members of the result are ignored.
        if (MappingAnalysisFactory.GetIgnoredMembers(mapping.MemberSymbol)?.FirstOrDefault(name => !inlinedBody
                .DescendantNodesAndSelf(static node => node is not AssignmentExpressionSyntax)
                .OfType<AssignmentExpressionSyntax>().Any(assignment => assignment.Left is IdentifierNameSyntax member && member.Identifier.ValueText == name)) is { } unknown)
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.UpdatableNotUpdatableInPlace,
                mapping.MethodSymbol.Locations.FirstOrDefault(), mapping.MethodSymbol.Name, $"the mapping does not set the ignored member '{unknown}'"));
            return;
        }

        var lines = new List<string>();
        var updateBody = SyntaxFactory.ArrowExpressionClause((ExpressionSyntax)inlinedBody);
        if (!EmitHelpers.TryBuildUpdateAssignmentsWithInlining(
                updateBody.Expression,
                "dest",
                mapping.ReturnType,
                mapping.ParamType,
                details.ParameterNames,
                mapping.CollectionPolicy,
                mapping.IgnoredMembers,
                details.NullablePolicy,
                lines,
                out var failureReason))
        {
            if (failureReason != null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.UpdatableNotUpdatableInPlace,
                    mapping.MethodSymbol.Locations.FirstOrDefault(),
                    mapping.MethodSymbol.Name,
                    failureReason));
            }

            return;
        }

        var signature = MethodSignature.Build(mapping.Name, mapping.Parameters.Select(p => p.Type).Append(mapping.ReturnType), mapping.MethodSymbol.Arity);
        if (!context.MemberSignatures.TryReserve([signature], out var conflict))
        {
            context.ReportDiagnostic(Diagnostic.Create(DiagnosticDescriptors.GeneratedMemberConflict,
                mapping.MemberSymbol.Locations.FirstOrDefault(), mapping.Name, "generated update conflicts with " + conflict));
            return;
        }

        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated update method for <see cref=\"{details.DocumentationReference}\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine($"    /// <param name=\"{mapping.Parameters[0].Name}\">The source object to map values from. If null, no updates are performed.</param>");
            foreach (var parameter in mapping.Parameters.Skip(1))
            {
                members.AppendLine($"    /// <param name=\"{parameter.Name}\"/>");
            }
            members.AppendLine("    /// <param name=\"dest\">The destination object to update. If null, the new instance is created.</param>");
            members.AppendLine("    /// <returns>The updated destination object for method chaining, or the new destination instance if either parameter is null.</returns>");
            members.AppendLine("    " + details.AccessModifier + " static " + details.DestinationTypeName + " " + details.MethodName + details.MethodTypeParameterList + "(" + details.MethodParameterListWithNames + ", " + details.DestinationTypeName + " dest)");
            foreach (var constraintClause in details.MethodConstraintClauses)
            {
                members.AppendLine("        " + constraintClause);
            }
            members.AppendLine("    {");
            foreach (var line in lines)
            {
                members.AppendLine("        " + line);
            }
            members.AppendLine("    }");
        });
    }
}
