#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace AlephMapper.Generation;

/// <summary>
/// Keeps the result of a mapper while an edit cannot change it. The compiler asks for the result again after every edit
/// of the project, because it does not know which files a mapper depends on.
/// </summary>
internal static class MapperResultCache
{
    // An entry belongs to the file of the mapper: another version of the file is another tree, without entries.
    private static readonly ConditionalWeakTable<SyntaxTree, ConcurrentDictionary<(int Start, int Length, MapperAttributeKind Kind), Entry>> Entries = new();

    public static MapperGenerationResult GetOrCreate(GeneratorAttributeSyntaxContext context, MapperAttributeKind kind, Func<MapperGenerationResult> create)
    {
        var compilation = context.SemanticModel.Compilation;
        if (Find(compilation, context.TargetNode, kind) is { } known) return known;

        using var scope = GenerationScope.Enter(compilation);
        scope.Files.Add(context.TargetNode.SyntaxTree);
        var result = create();
        // A diagnostic has a position in its file, which any edit can move.
        foreach (var path in result.Diagnostics.Select(static diagnostic => diagnostic.FilePath).Where(static path => path is not null).Distinct())
            if (compilation.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == path) is { } file)
                scope.Files.Add(file);
        // The code of a referenced project cannot change without a new reference, which the declarations include.
        var span = context.TargetNode.Span;
        Entries.GetOrCreateValue(context.TargetNode.SyntaxTree)[(span.Start, span.Length, kind)] = new Entry(DeclarationSnapshot.Get(compilation), scope.Files.Where(compilation.ContainsSyntaxTree).ToImmutableArray(), result);
        return result;
    }

    /// <summary>Returns the result of an earlier compilation if it is also correct for this one.</summary>
    internal static MapperGenerationResult? Find(Compilation compilation, SyntaxNode target, MapperAttributeKind kind)
    {
        var key = (target.Span.Start, target.Span.Length, kind);
        if (!Entries.TryGetValue(target.SyntaxTree, out var entries) || !entries.TryGetValue(key, out var entry) ||
            !entry.Files.All(compilation.ContainsSyntaxTree) || entry.Declarations.GetChange(compilation).Affects(entry.Files)) return null;

        // The next edit is compared with this compilation, and the files of the earlier one can be collected.
        entries[key] = new Entry(DeclarationSnapshot.Get(compilation), entry.Files, entry.Result);
        return entry.Result;
    }

    private sealed class Entry(DeclarationSnapshot declarations, ImmutableArray<SyntaxTree> files, MapperGenerationResult result)
    {
        public DeclarationSnapshot Declarations { get; } = declarations;
        public ImmutableArray<SyntaxTree> Files { get; } = files;
        public MapperGenerationResult Result { get; } = result;
    }
}
