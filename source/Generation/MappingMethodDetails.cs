using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Security;

namespace AlephMapper.Generation;

/// <summary>
/// Caches the display strings shared by all emitters for a mapping method.
/// </summary>
internal sealed class MappingMethodDetails
{
    public MappingMethodDetails(MappingAnalysis mapping)
    {
        Mapping = mapping;
        var nullablePolicy = NullablePolicy.From(mapping.SemanticModel.Compilation);

        ParameterTypeNames = mapping.Parameters
            .Select(parameter => TypeDisplay.ForSymbol(parameter.Type, parameter.NullableAnnotation, nullablePolicy))
            .ToArray();
        DestinationTypeName = TypeDisplay.ForSymbol(mapping.ReturnType, mapping.ReturnType.NullableAnnotation, nullablePolicy);
        SourceTypeName = TypeDisplay.ForSymbol(mapping.ParamType, mapping.ParamType.NullableAnnotation, nullablePolicy);
        MethodName = IdentifierNames.Escape(mapping.Name);
        ParameterNames = mapping.Parameters.Select(parameter => IdentifierNames.Escape(parameter.Name)).ToArray();
        SourceName = ParameterNames[0];
        AccessModifier = CompanionAccessibility.GetModifier(mapping.ContainingType, mapping.MemberSymbol,
            mapping.Parameters.Select(parameter => parameter.Type)
                .Concat([mapping.ReturnType])
                .Concat(mapping.MethodSymbol.TypeParameters.SelectMany(parameter => parameter.ConstraintTypes)));
        // The compiler writes this ID to the documentation file for any cref. Unlike a C# cref, it cannot fail to
        // parse or bind, whatever the parameter types are. The IDs of extension block members contain '<'.
        DocumentationReference = SecurityElement.Escape(mapping.MemberSymbol.GetDocumentationCommentId());
        MethodParameterListWithNames = string.Join(", ", mapping.Parameters.Select(parameter =>
            $"{TypeDisplay.ForSymbol(parameter.Type, parameter.NullableAnnotation, nullablePolicy)} {IdentifierNames.Escape(parameter.Name)}"));
        ExtraExpressionParameterTypeNames = ParameterTypeNames.Skip(1).ToArray();
        ExtraExpressionParameterListWithNames = string.Join(", ", mapping.Parameters.Skip(1).Select(parameter =>
            $"{TypeDisplay.ForSymbol(parameter.Type, parameter.NullableAnnotation, nullablePolicy)} {IdentifierNames.Escape(parameter.Name)}"));
        LambdaParameters = mapping.Parameters.Count == 1
            ? SourceName
            : "(" + string.Join(", ", ParameterNames) + ")";
        ProjectionLambdaParameter = SourceName;
        MethodTypeParameterList = mapping.MethodSymbol.TypeParameters.Length == 0
            ? string.Empty
            : "<" + string.Join(", ", mapping.MethodSymbol.TypeParameters.Select(static parameter => IdentifierNames.EscapeType(parameter.Name))) + ">";
        MethodTypeParameterCount = mapping.MethodSymbol.TypeParameters.Length;
        MethodConstraintClauses = BuildConstraintClauses(mapping.MethodSymbol.TypeParameters, nullablePolicy);
        NullablePolicy = nullablePolicy;
    }

    public MappingAnalysis Mapping { get; }
    public string[] ParameterTypeNames { get; }
    public string DestinationTypeName { get; }
    public string SourceTypeName { get; }
    /// <summary>The name of the mapping as it is written in code.</summary>
    public string MethodName { get; }
    /// <summary>The names of the parameters as they are written in code.</summary>
    public string[] ParameterNames { get; }
    public string SourceName { get; }
    /// <summary>The accessibility of the companions with the same signature types as the mapping.</summary>
    public string AccessModifier { get; }
    /// <summary>The value of a <c>cref</c> attribute that refers to the mapping.</summary>
    public string DocumentationReference { get; }
    public string MethodParameterListWithNames { get; }
    public string[] ExtraExpressionParameterTypeNames { get; }
    public string ExtraExpressionParameterListWithNames { get; }
    public string LambdaParameters { get; }
    public string ProjectionLambdaParameter { get; }
    public string MethodTypeParameterList { get; }
    public int MethodTypeParameterCount { get; }
    public IReadOnlyList<string> MethodConstraintClauses { get; }
    public NullablePolicy NullablePolicy { get; }

    private static IReadOnlyList<string> BuildConstraintClauses(
        ImmutableArray<ITypeParameterSymbol> typeParameters,
        NullablePolicy nullablePolicy)
    {
        var clauses = new List<string>();
        foreach (var typeParameter in typeParameters)
        {
            var constraints = new List<string>();
            if (typeParameter.HasUnmanagedTypeConstraint)
            {
                constraints.Add("unmanaged");
            }
            else if (typeParameter.HasValueTypeConstraint)
            {
                constraints.Add("struct");
            }
            else if (typeParameter.HasReferenceTypeConstraint)
            {
                constraints.Add(nullablePolicy.AnnotationsEnabled &&
                    typeParameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.Annotated
                    ? "class?"
                    : "class");
            }
            else if (typeParameter.HasNotNullConstraint)
            {
                constraints.Add("notnull");
            }

            constraints.AddRange(typeParameter.ConstraintTypes.Select(type =>
                TypeDisplay.ForSymbol(type, type.NullableAnnotation, nullablePolicy)));

            if (typeParameter.HasConstructorConstraint && !typeParameter.HasValueTypeConstraint)
            {
                constraints.Add("new()");
            }

            if (constraints.Count > 0)
            {
                clauses.Add($"where {IdentifierNames.EscapeType(typeParameter.Name)} : {string.Join(", ", constraints)}");
            }
        }

        return clauses;
    }
}
