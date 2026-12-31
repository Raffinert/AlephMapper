#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AlephMapper.Generation;

/// <summary>
/// The declarations of a compilation: everything that code in another file can depend on. An edit inside a method body
/// does not change them. The value of a field that is not a constant is not compared either, so code that reads it must
/// use <see cref="GenerationScope"/>.
/// </summary>
internal sealed class DeclarationSnapshot
{
    private static readonly ConditionalWeakTable<Compilation, DeclarationSnapshot> Snapshots = new();

    private readonly object _lock = new();
    private readonly CompilationOptions _options;
    private readonly string? _assemblyName;
    private readonly ImmutableArray<MetadataReference> _references;
    private readonly ImmutableArray<SyntaxTree> _files;
    private WeakReference<Compilation>? _compared;
    private DeclarationChange _change = DeclarationChange.Everything;

    private DeclarationSnapshot(Compilation compilation)
    {
        _options = compilation.Options;
        _assemblyName = compilation.AssemblyName;
        _references = compilation.ExternalReferences;
        _files = ((CSharpCompilation)compilation).SyntaxTrees;
    }

    public static DeclarationSnapshot Get(Compilation compilation) =>
        Snapshots.GetValue(compilation, static key => new DeclarationSnapshot(key));

    /// <summary>Returns what the compilation declares differently. The answer is calculated once for all mappers.</summary>
    public DeclarationChange GetChange(Compilation compilation)
    {
        lock (_lock)
        {
            if (_compared is null || !_compared.TryGetTarget(out var compared) || compared != compilation)
            {
                _change = Compare(compilation);
                _compared = new WeakReference<Compilation>(compilation);
            }

            return _change;
        }
    }

    private DeclarationChange Compare(Compilation compilation)
    {
        var files = ((CSharpCompilation)compilation).SyntaxTrees;
        if (files.Length != _files.Length || compilation.AssemblyName != _assemblyName ||
            !compilation.Options.Equals(_options) || !compilation.ExternalReferences.SequenceEqual(_references)) return DeclarationChange.Everything;

        var changes = new List<ChangedDeclaration>();
        for (var index = 0; index < files.Length; index++)
        {
            var (before, after) = (_files[index], files[index]);
            if (before == after) continue;
            if (before.FilePath != after.FilePath || !before.Options.Equals(after.Options)) return DeclarationChange.Everything;
            if (!after.IsEquivalentTo(before, topLevel: true) &&
                !FileDeclarations.Get(before).TryAddChanges(FileDeclarations.Get(after), changes)) return DeclarationChange.Everything;
        }

        return new DeclarationChange(changes, files);
    }
}
