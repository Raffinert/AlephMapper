#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace AlephMapper.Generation;

/// <summary>
/// Records the files whose code is read while the result of one mapper is created. The result depends on their method
/// bodies, but only on the declarations of other files. All code that reads the source of a symbol must therefore call
/// <see cref="ReadSyntax"/> or <see cref="GetModel"/>.
/// </summary>
internal sealed class GenerationScope(Compilation compilation) : IDisposable
{
    [ThreadStatic] private static GenerationScope? _current;

    private readonly GenerationScope? _outer = _current;
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];

    public HashSet<SyntaxTree> Files { get; } = [];

    public static GenerationScope Enter(Compilation compilation) => _current = new GenerationScope(compilation);

    /// <summary>Returns the semantic model of a file. One model is used for the mapper, because it remembers what it has analyzed.</summary>
    public static SemanticModel GetModel(Compilation compilation, SyntaxTree tree)
    {
        if (_current is not { } scope || scope.Compilation != compilation) return compilation.GetSemanticModel(tree);
        scope.Files.Add(tree);
        if (!scope._models.TryGetValue(tree, out var model)) scope._models[tree] = model = compilation.GetSemanticModel(tree);
        return model;
    }

    public static SyntaxNode Read(SyntaxReference reference, CancellationToken cancellationToken)
    {
        _current?.Files.Add(reference.SyntaxTree);
        return reference.GetSyntax(cancellationToken);
    }

    private Compilation Compilation { get; } = compilation;

    public void Dispose() => _current = _outer;
}

internal static class SyntaxReferenceExtensions
{
    /// <summary>Returns the declaration, and records that the current mapper depends on the code of its file.</summary>
    public static SyntaxNode ReadSyntax(this SyntaxReference reference, CancellationToken cancellationToken = default) =>
        GenerationScope.Read(reference, cancellationToken);
}
