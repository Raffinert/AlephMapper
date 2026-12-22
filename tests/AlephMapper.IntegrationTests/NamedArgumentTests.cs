using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

// Expression trees allow neither named arguments (CS0853) nor omitted optional arguments (CS0854), so
// projectable mappers make them positional. The rewritten call must pass the same values as the original.

public enum NamedArgumentKind { None, Primary = 2 }

public record NamedArgumentAddress(string Street, string City);

public record NamedArgumentTarget(int Id, string First, string Last, NamedArgumentAddress Address, List<NamedArgumentAddress> Others);

public record NamedArgumentDefaults(
    int Id,
    string Text = "a\"b",
    int? Number = 5,
    NamedArgumentKind Kind = NamedArgumentKind.Primary,
    decimal Price = 1.5m,
    short Small = -3,
    DateTime Date = default,
    string? Missing = null,
    bool Flag = true);

public class NamedArgumentOverloads
{
    public NamedArgumentOverloads(string? name) => Selected = "name:" + name;
    public NamedArgumentOverloads(Uri? link) => Selected = "link:" + link;
    public string Selected { get; }
}

public class NamedArgumentGrid
{
    public string this[int row, int column] => row + ":" + column;
}

public class NamedArgumentSource
{
    public int Id { get; set; }
    public string First { get; set; } = "";
    public string Last { get; set; } = "";
    public string Street { get; set; } = "";
    public string City { get; set; } = "";
    public NamedArgumentGrid Grid { get; set; } = new();
    public List<NamedArgumentSource> Others { get; set; } = [];
}

public class NamedArgumentCalls
{
    public string Method { get; set; } = "";
    public string Cell { get; set; } = "";
    public string Params { get; set; } = "";
    public string? Overload { get; set; }
}

public record NamedArgumentSwappedTarget(string Last, string First, int Id);

public record NamedArgumentSimpleTarget(int Id, string First, string Last);

public record NamedArgumentName(string First, string Last);

public record NamedArgumentReversedName(string Last, string First);

public record NamedArgumentEmployeeDto(int Id, string FullName, string? DepartmentName, bool IsActive = true);

[Projectable]
public static partial class NamedArgumentMapper
{
    public static NamedArgumentAddress ToAddress(NamedArgumentSource source) => new(City: source.City, Street: source.Street);

    public static NamedArgumentTarget Map(NamedArgumentSource source) => new(
        Id: source.Id,
        Last: source.Last,
        First: source.First,
        Address: new NamedArgumentAddress(Street: source.Street, City: source.City),
        Others: source.Others.Select(selector: ToAddress).ToList());

    public static NamedArgumentDefaults MapDefaults(NamedArgumentSource source) => new(source.Id, Flag: false);

    public static NamedArgumentCalls MapCalls(NamedArgumentSource source) => new()
    {
        Method = source.First.Replace(newValue: "X", oldValue: "A"),
        Cell = source.Grid[column: 2, row: 1],
        Params = Join(separator: "-", source.First, source.Last),
        Overload = new NamedArgumentOverloads(link: null).Selected,
    };

    // Both parameters are strings, so binding by position would swap the values without a compiler error.
    [Adapt(typeof(NamedArgumentSource), typeof(NamedArgumentReversedName), Name = "Reversed")]
    public static NamedArgumentName MapName(NamedArgumentSource source) =>
        new NamedArgumentName(First: source.First, Last: source.Last);

    [Adapt(typeof(NamedArgumentSource), typeof(NamedArgumentSwappedTarget), Name = "Swapped")]
    public static NamedArgumentSimpleTarget MapSimple(NamedArgumentSource source) =>
        new(Id: source.Id, First: source.First, Last: source.Last);

    public static NamedArgumentEmployeeDto ToEmployeeDto(Employee employee) => new(
        DepartmentName: employee.Department!.Name,
        FullName: employee.FirstName + " " + employee.LastName,
        Id: employee.Id);

    private static string Join(string separator, params string[] values) => string.Join(separator, values);
}

public class NamedArgumentTests
{
    private static NamedArgumentSource CreateSource() => new()
    {
        Id = 7,
        First = "Ada",
        Last = "Lovelace",
        Street = "Main",
        City = "London",
        Others = [new() { Street = "Side", City = "Paris" }]
    };

    [Test]
    public async Task Projected_constructor_arguments_match_their_parameters()
    {
        var projected = NamedArgumentMapper.MapExpression().Compile()(CreateSource());

        await Assert.That(projected.Id).IsEqualTo(7);
        await Assert.That(projected.First).IsEqualTo("Ada");
        await Assert.That(projected.Last).IsEqualTo("Lovelace");
        await Assert.That(projected.Address).IsEqualTo(new NamedArgumentAddress("Main", "London"));
        await Assert.That(projected.Others.Single()).IsEqualTo(new NamedArgumentAddress("Side", "Paris"));
    }

    [Test]
    public async Task Omitted_optional_arguments_use_their_declared_defaults()
    {
        var source = CreateSource();

        await Assert.That(NamedArgumentMapper.MapDefaultsExpression().Compile()(source))
            .IsEqualTo(NamedArgumentMapper.MapDefaults(source));
    }

    [Test]
    public async Task Projected_method_indexer_and_overloaded_calls_match_the_original()
    {
        var projected = NamedArgumentMapper.MapCallsExpression().Compile()(CreateSource());

        await Assert.That(projected.Method).IsEqualTo("Xda");
        await Assert.That(projected.Cell).IsEqualTo("1:2");
        await Assert.That(projected.Params).IsEqualTo("Ada-Lovelace");
        await Assert.That(projected.Overload).IsEqualTo("link:");
    }

    [Test]
    public async Task Adapted_constructor_with_another_parameter_order_is_bound_by_name()
    {
        var source = CreateSource();
        var reversed = new NamedArgumentReversedName(Last: "Lovelace", First: "Ada");
        var swapped = new NamedArgumentSwappedTarget(Last: "Lovelace", First: "Ada", Id: 7);

        await Assert.That(NamedArgumentMapper.Reversed(source)).IsEqualTo(reversed);
        await Assert.That(NamedArgumentMapper.ReversedExpression().Compile()(source)).IsEqualTo(reversed);
        await Assert.That(NamedArgumentMapper.Swapped(source)).IsEqualTo(swapped);
        await Assert.That(NamedArgumentMapper.SwappedExpression().Compile()(source)).IsEqualTo(swapped);
    }

    [Test]
    public async Task Named_constructor_arguments_are_translated_by_ef_core()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();

        var employee = await database.Context.Employees
            .Where(employee => employee.Id == 1)
            .Select(NamedArgumentMapper.ToEmployeeDtoExpression())
            .SingleAsync();

        await Assert.That(employee.Id).IsEqualTo(1);
        await Assert.That(employee.FullName).StartsWith("John ");
        await Assert.That(employee.DepartmentName).IsEqualTo("Engineering");
        await Assert.That(employee.IsActive).IsTrue();
    }
}
