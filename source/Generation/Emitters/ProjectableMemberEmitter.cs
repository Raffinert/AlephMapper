using AlephMapper.Diagnostics;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using System.Linq;

namespace AlephMapper.Generation.Emitters;

internal static class ProjectableMemberEmitter
{
    public static void Emit(MappingMethodDetails details, MapperGenerationContext context)
    {
        var mapping = details.Mapping;
        if (!mapping.IsProjectable)
        {
            return;
        }

        if (CompanionDiagnostics.FindInvalidName(mapping.ProjectionName, mapping, mapping.MemberSymbol.Locations.FirstOrDefault()) is { } invalidName)
        {
            context.ReportDiagnostic(invalidName);
            return;
        }

        var options = new InliningOptions(
            GenerationTarget.Expression, mapping.NullStrategy, mapping.ReturnType, details.NullablePolicy);
        var inliner = new InliningResolver(mapping.SemanticModel, context.MappingsByMethod, options);
        var inlinedBody = inliner.VisitBody(mapping)
            .WithoutLeadingTrivia()
            .WithoutTrailingTrivia();
        context.AddInlinedCode(mapping, inliner);

        var problem = CompanionDiagnostics.FindHelperProblem(inliner, mapping, DiagnosticDescriptors.ProjectableCircularReferences) ??
                      CompanionDiagnostics.FindLoweringProblem(inliner, mapping) ??
                      CompanionDiagnostics.FindPreservedNullConditional(inliner, mapping) ??
                      CompanionDiagnostics.FindUnsupportedSyntax(inliner, mapping);
        if (problem is not null)
        {
            context.ReportDiagnostic(problem);
            return;
        }

        var expressionMethodName = mapping.ProjectionName;
        var signature = MethodSignature.Build(expressionMethodName, mapping.Parameters.Skip(1).Select(p => p.Type), mapping.MethodSymbol.Arity);
        if (!context.MemberSignatures.TryReserve([signature], out var conflict))
        {
            var descriptor = mapping.ReceiverSymbol is not null
                ? DiagnosticDescriptors.UnsupportedExtensionMember : DiagnosticDescriptors.GeneratedMemberConflict;
            context.ReportDiagnostic(Diagnostic.Create(descriptor, mapping.MemberSymbol.Locations.FirstOrDefault(),
                mapping.Name, "the generated factory signature conflicts with another member: " + conflict +
                              "; set Name in [Projectable], for example \"{Name}{Source}Expression\", to give it another name"));
            return;
        }
        CompanionDiagnostics.ReportOpaqueCalls(inliner, mapping, context);
        var nullStrategyDescription = mapping.NullStrategy switch
        {
            NullConditionalRewrite.None => "Null-conditional operators are preserved as-is in the expression tree.",
            NullConditionalRewrite.Ignore => "Null-conditional operators are ignored and treated as regular member access.",
            NullConditionalRewrite.Auto when options.IsPredicate =>
                "Null-conditional operators are removed from member paths and rewritten as explicit null checks elsewhere.",
            NullConditionalRewrite.Auto or NullConditionalRewrite.Rewrite => "Null-conditional operators are rewritten as explicit null checks for better compatibility.",
            _ => "Default null handling strategy is applied."
        };
        var funcTypeArguments = string.Join(", ", new[] { details.SourceTypeName, details.DestinationTypeName });
        var prettyBody = PrettyPrinter.Print(inlinedBody, 2);
        var expressionMethodParameters = string.IsNullOrEmpty(details.ExtraExpressionParameterListWithNames)
            ? "()"
            : "(" + details.ExtraExpressionParameterListWithNames + ")";

        context.AppendMember(members =>
        {
            members.AppendLine("    /// <summary>");
            members.AppendLine($"    /// This is an auto-generated expression companion for <see cref=\"{details.DocumentationReference}\"/>.");
            members.AppendLine("    /// </summary>");
            members.AppendLine("    /// <remarks>");
            members.AppendLine("    /// <para>");
            members.AppendLine($"    /// Null handling strategy: {nullStrategyDescription}");
            members.AppendLine("    /// </para>");
            members.AppendLine("    /// </remarks>");
            var declaration = $"    {details.AccessModifier} static global::System.Linq.Expressions.Expression<global::System.Func<" + funcTypeArguments + ">> " +
                              expressionMethodName + details.MethodTypeParameterList + expressionMethodParameters;
            if (details.MethodConstraintClauses.Count == 0)
            {
                members.AppendLine(declaration + " =>");
            }
            else
            {
                members.AppendLine(declaration);
                foreach (var constraintClause in details.MethodConstraintClauses)
                {
                    members.AppendLine("        " + constraintClause);
                }
                members.AppendLine("        => ");
            }
            members.Append("        " + details.ProjectionLambdaParameter + " => ");
            members.AppendLine(prettyBody + ";");
        });
    }
}
