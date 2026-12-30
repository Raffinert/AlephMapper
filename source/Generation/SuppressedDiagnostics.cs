#nullable enable

using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;

namespace AlephMapper.Generation;

/// <summary>
/// Finds the warnings and errors that <c>[Experimental]</c> and <c>[Obsolete]</c> produce for the code of a mapping.
/// The compiler already reports them for the mapping itself, where the user can suppress them. A <c>#pragma</c> of the
/// user's file has no effect on the generated file, so the generated copy of the code must not report them again.
/// </summary>
internal sealed class SuppressedDiagnostics
{
    private readonly HashSet<ISymbol> _visited = new(SymbolEqualityComparer.Default);
    private readonly HashSet<MappingAnalysis> _mappings = [];
    private readonly SortedSet<string> _ids = new(System.StringComparer.Ordinal);

    public IEnumerable<string> Ids => _ids;

    public void AddCode(MappingAnalysis mapping)
    {
        if (!_mappings.Add(mapping)) return;

        foreach (var parameter in mapping.Parameters) AddSymbol(parameter.Type);
        AddSymbol(mapping.ReturnType);
        foreach (var constraint in mapping.MethodSymbol.TypeParameters.SelectMany(parameter => parameter.ConstraintTypes))
            AddSymbol(constraint);

        // The generated code also names types that are only inferred in the mapping, for example in casts.
        foreach (var expression in mapping.BodyExpression.DescendantNodesAndSelf().OfType<ExpressionSyntax>())
        {
            AddSymbol(mapping.SemanticModel.GetSymbolInfo(expression).Symbol);
            var type = mapping.SemanticModel.GetTypeInfo(expression);
            AddSymbol(type.Type);
            AddSymbol(type.ConvertedType);
        }
    }

    public void AddSymbol(ISymbol? symbol)
    {
        if (symbol is null || !_visited.Add(symbol)) return;

        foreach (var attribute in symbol.GetAttributes()) AddAttribute(attribute);
        switch (symbol)
        {
            case IArrayTypeSymbol array:
                AddSymbol(array.ElementType);
                break;
            case INamedTypeSymbol type:
                foreach (var argument in type.TypeArguments) AddSymbol(argument);
                break;
            case IMethodSymbol method:
                foreach (var argument in method.TypeArguments) AddSymbol(argument);
                break;
            // Reading or assigning a property can be marked separately from the property.
            case IPropertySymbol property:
                AddSymbol(property.GetMethod);
                AddSymbol(property.SetMethod);
                break;
        }

        AddSymbol(symbol.ContainingType);
        AddSymbol(symbol.ContainingModule);
        AddSymbol(symbol.ContainingAssembly);
    }

    /// <summary>Adds the members of a type that replaces an original type of the mapping, as far as the code uses them.</summary>
    public void AddAdaptedType(ITypeSymbol type, ExpressionSyntax body)
    {
        var names = new HashSet<string>(body.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Select(name => name.Identifier.ValueText));
        AddAdaptedType(type, names, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
    }

    private void AddAdaptedType(ITypeSymbol type, HashSet<string> names, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type)) return;

        AddSymbol(type);
        if (type is IArrayTypeSymbol array) AddAdaptedType(array.ElementType, names, visited);
        if (type is not INamedTypeSymbol named) return;

        foreach (var argument in named.TypeArguments) AddAdaptedType(argument, names, visited);
        foreach (var constructor in named.InstanceConstructors) AddSymbol(constructor);
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers().Where(member => member is IPropertySymbol or IFieldSymbol && names.Contains(member.Name)))
            {
                AddSymbol(member);
                if (((member as IPropertySymbol)?.Type ?? (member as IFieldSymbol)?.Type) is { } memberType)
                    AddAdaptedType(memberType, names, visited);
            }
        }
    }

    private void AddAttribute(AttributeData attribute)
    {
        switch (attribute.AttributeClass?.ToDisplayString())
        {
            case "System.Diagnostics.CodeAnalysis.ExperimentalAttribute":
                AddId(attribute.ConstructorArguments.FirstOrDefault().Value as string);
                break;
            case "System.ObsoleteAttribute":
                var customId = attribute.NamedArguments.FirstOrDefault(argument => argument.Key == "DiagnosticId").Value.Value as string;
                AddId(customId ?? (attribute.ConstructorArguments.Length == 0 ? "CS0612" : "CS0618"));
                break;
        }
    }

    private void AddId(string? id)
    {
        if (id is not null && SyntaxFacts.IsValidIdentifier(id)) _ids.Add(id);
    }
}
