namespace AlephMapper.Tests;

public class CollectionExpressionChild { public int Value { get; set; } }

public class CollectionExpressionChildDto { public int Value { get; set; } }

public class CollectionExpressionSource
{
    public string Name { get; set; }
    public List<int> Numbers { get; set; }
    public int[] Extra { get; set; }
    public List<string> Tags { get; set; }
    public List<string> Optional { get; set; }
    public List<CollectionExpressionChild> Children { get; set; }
}

public class CollectionExpressionTarget
{
    public List<CollectionExpressionChildDto> Children { get; set; }
    public int[] NumbersArray { get; set; }
    public int[] Empty { get; set; }
    public List<int> Mixed { get; set; }
    public IEnumerable<int> Sequence { get; set; }
    public IReadOnlyList<string> ReadOnly { get; set; }
    public ICollection<int> Mutable { get; set; }
    public HashSet<int> Set { get; set; }
    public HashSet<string> EmptySet { get; set; }
    public List<long> Widened { get; set; }
    public List<object> Covariant { get; set; }
    public List<List<int>> Nested { get; set; }
    public List<string> Fallback { get; set; }
}

// Collection expressions are rewritten into expression-tree compatible creations.
[Projectable]
internal static partial class CollectionExpressionMapper
{
    public static CollectionExpressionChildDto ToChildDto(CollectionExpressionChild child) => new() { Value = child.Value };

    public static CollectionExpressionTarget Map(CollectionExpressionSource source) => new()
    {
        Children = [.. source.Children.Select(ToChildDto)],
        NumbersArray = [.. source.Numbers],
        Empty = [],
        Mixed = [0, .. source.Numbers, .. source.Extra, 99],
        Sequence = [.. source.Numbers, 1],
        ReadOnly = [source.Name, "fixed"],
        Mutable = [.. source.Extra],
        Set = [1, .. source.Numbers],
        EmptySet = [],
        Widened = [.. source.Numbers],
        Covariant = [source.Name, .. source.Tags],
        Nested = [[.. source.Numbers], [source.Numbers.Count]],
        Fallback = source.Optional ?? [],
    };
}
