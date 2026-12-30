using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public enum InterpolationKind { None, Small, Large }

public class InterpolationSource
{
    public string? Name { get; set; }
    public decimal Price { get; set; }
    public InterpolationKind Kind { get; set; }
}

public class InterpolationTarget
{
    public string Text { get; set; } = "";
}

public static class InterpolationLabels
{
    public static string Prefix { get; } = "item";
}

[Projectable]
public static partial class InterpolationMapper
{
    public static string Name(InterpolationSource source) => source.Name == null ? "a:b" : source.Name;

    public static decimal Price(InterpolationSource source) => source.Price > 0 ? source.Price : 1.5m;

    public static string Kind(InterpolationSource source) => source.Kind switch
    {
        InterpolationKind.Small => "S",
        InterpolationKind.Large => "L",
        _ => "-"
    };

    public static string Describe(InterpolationSource source) =>
        $"{InterpolationLabels.Prefix} {Name(source)} [{Kind(source)}] {Price(source),8:0.00}|{source.Price:0.0}";

    [Updatable]
    public static InterpolationTarget Map(InterpolationSource source) => new() { Text = $"{Name(source)}:{Kind(source)}" };

    public static string? DepartmentName(Employee employee) =>
        employee.Department == null ? "none" : employee.Department.Name;

    public static string EmployeeLabel(Employee employee) => $"{employee.FirstName} ({DepartmentName(employee)})";
}

public class InterpolationTests
{
    [Test]
    [Arguments(null, 0, InterpolationKind.None)]
    [Arguments("Lamp", 12, InterpolationKind.Large)]
    public async Task Projected_interpolation_matches_the_original(string? name, int price, InterpolationKind kind)
    {
        var source = new InterpolationSource { Name = name, Price = price, Kind = kind };
        var target = new InterpolationTarget();

        InterpolationMapper.Map(source, target);

        await Assert.That(InterpolationMapper.DescribeExpression().Compile()(source)).IsEqualTo(InterpolationMapper.Describe(source));
        await Assert.That(InterpolationMapper.MapExpression().Compile()(source).Text).IsEqualTo(InterpolationMapper.Map(source).Text);
        await Assert.That(target.Text).IsEqualTo(InterpolationMapper.Map(source).Text);
    }

    [Test]
    public async Task Inlined_conditional_in_an_interpolation_is_translated_by_ef_core()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();

        var label = await database.Context.Employees
            .Where(employee => employee.Id == 1)
            .Select(InterpolationMapper.EmployeeLabelExpression())
            .SingleAsync();

        await Assert.That(label).IsEqualTo("John (Engineering)");
    }
}
