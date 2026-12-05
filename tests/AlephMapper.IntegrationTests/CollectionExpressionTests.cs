using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

// Collection expressions ([], [a, b], [.. source]) are not allowed in expression trees (CS9175),
// so projectable mappers rewrite them. The rewritten expression must produce the same values
// as the original method and stay translatable by EF Core.

public class CollectionExpressionChild { public int Value { get; set; } }

public class CollectionExpressionChildDto { public int Value { get; set; } }

public class CollectionExpressionSource
{
    public string Name { get; set; } = "";
    public List<int> Numbers { get; set; } = [];
    public int[] Extra { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public List<string>? Optional { get; set; }
    public List<CollectionExpressionChild> Children { get; set; } = [];
}

public class CollectionExpressionTarget
{
    public List<CollectionExpressionChildDto> Children { get; set; } = [];
    public int[] NumbersArray { get; set; } = [];
    public string[] Literals { get; set; } = [];
    public List<int> Mixed { get; set; } = [];
    public IEnumerable<int> Sequence { get; set; } = [];
    public IReadOnlyList<string> ReadOnly { get; set; } = [];
    public ICollection<int> Mutable { get; set; } = [];
    public HashSet<int> Set { get; set; } = [];
    public HashSet<string> EmptySet { get; set; } = ["placeholder"];
    public List<long> Widened { get; set; } = [];
    public List<object> Boxed { get; set; } = [];
    public List<object> Covariant { get; set; } = [];
    public List<List<int>> Nested { get; set; } = [];
    public List<string> Fallback { get; set; } = [];
}

public class CollectionExpressionDepartmentDto
{
    public string? Name { get; set; }
    public List<string> EmployeeNames { get; set; } = [];
    public string[] Labels { get; set; } = [];
    public List<int> EmployeeIds { get; set; } = [];
}

[Projectable]
public static partial class CollectionExpressionMapper
{
    public static CollectionExpressionChildDto ToChildDto(CollectionExpressionChild child) => new() { Value = child.Value * 10 };

    public static CollectionExpressionTarget Map(CollectionExpressionSource source) => new()
    {
        Children = [.. source.Children.Select(ToChildDto)],
        NumbersArray = [.. source.Numbers],
        Literals = ["a", source.Name],
        Mixed = [0, .. source.Numbers, .. source.Extra, 99],
        Sequence = [.. source.Numbers, 1],
        ReadOnly = [source.Name, "fixed"],
        Mutable = [.. source.Extra],
        Set = [1, .. source.Numbers],
        EmptySet = [],
        Widened = [.. source.Numbers],
        Boxed = [.. source.Numbers],
        Covariant = [source.Name, .. source.Tags],
        Nested = [[.. source.Numbers], [source.Numbers.Count]],
        Fallback = source.Optional ?? [],
    };

    public static CollectionExpressionDepartmentDto ToDepartmentDto(Department department) => new()
    {
        Name = department.Name,
        EmployeeNames = [.. department.Employees.OrderBy(employee => employee.Id).Select(employee => employee.FirstName)],
        Labels = [department.Name ?? "", "department"],
        EmployeeIds = [.. department.Employees.OrderBy(employee => employee.Id).Select(employee => employee.Id)],
    };
}

public class CollectionExpressionTests
{
    private static CollectionExpressionSource CreateSource() => new()
    {
        Name = "Ada",
        Numbers = [2, 3],
        Extra = [7],
        Tags = ["x", "y"],
        Optional = null,
        Children = [new() { Value = 1 }, new() { Value = 2 }]
    };

    [Test]
    public async Task Projected_collection_expressions_match_the_original_method()
    {
        var source = CreateSource();
        var expected = CollectionExpressionMapper.Map(source);
        var projected = CollectionExpressionMapper.MapExpression().Compile()(source);

        await Assert.That(projected.Children.Select(c => c.Value)).IsEquivalentTo(expected.Children.Select(c => c.Value));
        await Assert.That(projected.NumbersArray).IsEquivalentTo(expected.NumbersArray);
        await Assert.That(projected.Literals).IsEquivalentTo(expected.Literals);
        await Assert.That(projected.Mixed).IsEquivalentTo(expected.Mixed);
        await Assert.That(projected.Sequence).IsEquivalentTo(expected.Sequence);
        await Assert.That(projected.ReadOnly).IsEquivalentTo(expected.ReadOnly);
        await Assert.That(projected.Mutable).IsEquivalentTo(expected.Mutable);
        await Assert.That(projected.Set).IsEquivalentTo(expected.Set);
        await Assert.That(projected.EmptySet).IsEquivalentTo(expected.EmptySet);
        await Assert.That(projected.Widened).IsEquivalentTo(expected.Widened);
        await Assert.That(projected.Boxed).IsEquivalentTo(expected.Boxed);
        await Assert.That(projected.Covariant).IsEquivalentTo(expected.Covariant);
        await Assert.That(projected.Nested.Count).IsEqualTo(expected.Nested.Count);
        await Assert.That(projected.Nested[0]).IsEquivalentTo(expected.Nested[0]);
        await Assert.That(projected.Nested[1]).IsEquivalentTo(expected.Nested[1]);
        await Assert.That(projected.Fallback).IsEquivalentTo(expected.Fallback);
    }

    [Test]
    public async Task Projected_collection_expressions_produce_the_expected_values()
    {
        var projected = CollectionExpressionMapper.MapExpression().Compile()(CreateSource());

        await Assert.That(projected.Children.Select(c => c.Value)).IsEquivalentTo([10, 20]);
        await Assert.That(projected.NumbersArray).IsEquivalentTo([2, 3]);
        await Assert.That(projected.Literals).IsEquivalentTo(["a", "Ada"]);
        await Assert.That(projected.Mixed).IsEquivalentTo([0, 2, 3, 7, 99]);
        await Assert.That(projected.Sequence).IsEquivalentTo([2, 3, 1]);
        await Assert.That(projected.ReadOnly).IsEquivalentTo(["Ada", "fixed"]);
        await Assert.That(projected.Mutable).IsEquivalentTo([7]);
        await Assert.That(projected.Set).IsEquivalentTo([1, 2, 3]);
        await Assert.That(projected.EmptySet).IsEmpty();
        await Assert.That(projected.Widened).IsEquivalentTo([2L, 3L]);
        await Assert.That(projected.Boxed).IsEquivalentTo([(object)2, 3]);
        await Assert.That(projected.Covariant).IsEquivalentTo(["Ada", (object)"x", "y"]);
        await Assert.That(projected.Fallback).IsEmpty();
    }

    [Test]
    public async Task Projected_collection_expressions_keep_order_of_elements_and_spreads()
    {
        var projected = CollectionExpressionMapper.MapExpression().Compile()(CreateSource());

        await Assert.That(projected.Mixed).IsEquivalentTo([0, 2, 3, 7, 99], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(projected.Covariant).IsEquivalentTo(["Ada", (object)"x", "y"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Collection_expressions_are_translated_by_ef_core()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();

        var departments = await database.Context.Departments
            .Where(department => department.Id == 1 || department.Id == 5)
            .OrderBy(department => department.Id)
            .Select(CollectionExpressionMapper.ToDepartmentDtoExpression())
            .ToListAsync();

        await Assert.That(departments.Count).IsEqualTo(2);
        await Assert.That(departments[0].EmployeeNames).IsEquivalentTo(["John", "Jane"]);
        await Assert.That(departments[0].EmployeeIds).IsEquivalentTo([1, 2]);
        await Assert.That(departments[0].Labels).IsEquivalentTo(["Engineering", "department"]);
        await Assert.That(departments[1].EmployeeNames).IsEmpty();
        await Assert.That(departments[1].Labels).IsEquivalentTo(["Finance", "department"]);
    }
}
