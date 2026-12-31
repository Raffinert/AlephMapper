#nullable enable

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace AlephMapper.Generation;

/// <summary>
/// The declarations that are different in two compilations. A mapper is affected if the code that it reads mentions one
/// of them, or mentions a type whose declaration leads to one of them. Only names are compared, without their meaning,
/// so a mapper can be generated again without need, but not the other way round.
/// </summary>
internal sealed class DeclarationChange(List<ChangedDeclaration>? changes, ImmutableArray<SyntaxTree> files)
{
    /// <summary>A change that can affect any code, such as another reference or a global using directive.</summary>
    public static DeclarationChange Everything { get; } = new(null, ImmutableArray<SyntaxTree>.Empty);

    private readonly object _lock = new();
    private readonly HashSet<string> _changedNames = [.. changes?.SelectMany(static change => change.Names) ?? []];
    // Names that do not lead to a change. Mappers of a project mostly use the same types.
    private readonly HashSet<string> _unaffected = [];
    private Dictionary<string, List<TypeDeclaration>>? _types;
    private string[] _globalNames = [];

    public bool Affects(ImmutableArray<SyntaxTree> readFiles)
    {
        if (changes is null) return true;
        if (changes.Count == 0) return false;
        lock (_lock)
        {
            _types ??= CreateIndex();
            var visited = new HashSet<string>();
            if (Visit(readFiles, visited, _unaffected, stopAtChange: true))
            {
                _unaffected.UnionWith(visited);
                return false;
            }

            // The code mentions a changed name, but perhaps not its containing type or a changed member.
            visited.Clear();
            Visit(readFiles, visited, [], stopAtChange: false);
            return changes.Any(change => change.Affects(visited));
        }
    }

    /// <summary>Visits all names to which the code leads. Returns false if it stopped at a changed name.</summary>
    private bool Visit(ImmutableArray<SyntaxTree> readFiles, HashSet<string> visited, HashSet<string> skipped, bool stopAtChange)
    {
        var reached = new HashSet<TypeDeclaration>();
        var pending = new Stack<string[]>(readFiles.Select(static file => FileDeclarations.Get(file).Names));
        pending.Push(_globalNames);
        while (pending.Count > 0)
        {
            foreach (var name in pending.Pop())
            {
                if (skipped.Contains(name) || !visited.Add(name)) continue;
                if (stopAtChange && _changedNames.Contains(name)) return false;
                if (!_types!.TryGetValue(name, out var types)) continue;
                // A nested type is found by its own name and by the names of its containing types, whichever comes last.
                foreach (var type in types)
                    if ((type.ContainerNames.Length == 0 || type.LookupNames.Any(IsMentioned) && type.ContainerNames.All(IsMentioned)) && reached.Add(type))
                        pending.Push(type.Names);
            }
        }

        return true;

        bool IsMentioned(string name) => visited.Contains(name) || skipped.Contains(name);
    }

    private Dictionary<string, List<TypeDeclaration>> CreateIndex()
    {
        var index = new Dictionary<string, List<TypeDeclaration>>();
        var declarations = files.Select(FileDeclarations.Get).ToArray();
        _globalNames = declarations.SelectMany(static file => file.GlobalUsingNames).Distinct().ToArray();
        foreach (var type in declarations.SelectMany(static file => file.Types))
        foreach (var name in type.LookupNames.Concat(type.ContainerNames))
        {
            if (!index.TryGetValue(name, out var types)) index[name] = types = [];
            types.Add(type);
        }

        return index;
    }
}
