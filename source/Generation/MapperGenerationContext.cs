using AlephMapper.Diagnostics;
using AlephMapper.Models;
using AlephMapper.SyntaxRewriters;
using Microsoft.CodeAnalysis;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace AlephMapper.Generation;

/// <summary>
/// Holds the mutable state for one generated mapper file. Feature emitters use
/// this instead of sharing source-output orchestration concerns.
/// </summary>
internal sealed class MapperGenerationContext(
    INamedTypeSymbol mapperType,
    MappingCatalog mappingsByMethod)
{
    private bool _hasMembers;

    public INamedTypeSymbol MapperType { get; } = mapperType;
    public MappingCatalog MappingsByMethod { get; } = mappingsByMethod;
    public GeneratedMemberRegistry MemberSignatures { get; } = new(mapperType);
    public HashSet<string> UsingDirectives { get; } = new(StringComparer.Ordinal);
    public SuppressedDiagnostics SuppressedDiagnostics { get; } = new();
    public StringBuilder Members { get; } = new();
    private List<GenerationDiagnostic> Diagnostics { get; } = new();

    public ImmutableArray<GenerationDiagnostic> GetDiagnostics() => Diagnostics.ToImmutableArray();

    public void ReportDiagnostic(Diagnostic diagnostic)
    {
        var reported = GenerationDiagnostic.From(diagnostic);
        // The body cannot be used for any companion of the mapping, so one warning is enough.
        if (reported.Id != DiagnosticDescriptors.UnsupportedMappingMethod.Id || !Diagnostics.Contains(reported)) Diagnostics.Add(reported);
    }

    public void AddUsings(IEnumerable<string> usingDirectives)
    {
        UsingDirectives.UnionWith(usingDirectives);
    }

    /// <summary>Collects what the file needs to contain the code of a mapping and of its inlined helpers.</summary>
    public void AddInlinedCode(MappingAnalysis mapping, InliningResolver inliner)
    {
        foreach (var source in inliner.InlinedMappings.Concat([mapping]))
        {
            AddUsings(source.UsingDirectives);
            SuppressedDiagnostics.AddCode(source);
        }
    }

    public void AppendMember(Action<StringBuilder> writeMember)
    {
        if (_hasMembers)
        {
            Members.AppendLine();
        }

        if (MapperType.IsStatic)
        {
            writeMember(Members);
        }
        else
        {
            // The type is the user's own code, so only the generated members are marked as generated.
            var member = new StringBuilder();
            writeMember(member);
            Members.Append(MapperFileEmitter.MarkGenerated(member.ToString()));
        }

        _hasMembers = true;
    }
}
