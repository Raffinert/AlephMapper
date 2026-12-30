using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

[Projectable(Name = "{0}")]
public static partial class SameNameMapper
{
    public static NullPolicyDepartmentDto Map(Department department) => new()
    {
        Id = department.Id,
        Name = department.Name
    };

    [Projectable(Name = "WhereNamed")]
    public static bool HasName(Department department, string name) => department.Name == name;
}

[Projectable(Name = "{Name}{Source}Expression")]
public static partial class OverloadMapper
{
    public static NullPolicyDepartmentDto ToDto(this Department department) => new() { Id = department.Id, Name = department.Name };
    public static NullPolicyDepartmentDto ToDto(this Employee employee) => new() { Id = employee.Id, Name = employee.FirstName };
}

public class ExpressionNamingTests
{
    [Test]
    public async Task Custom_names_work_in_a_query()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        database.Context.Departments.Add(new Department { Name = "Naming" });
        await database.Context.SaveChangesAsync();

        var projected = await database.Context.Departments
            .Where(SameNameMapper.WhereNamed("Naming"))
            .Select(SameNameMapper.Map())
            .SingleAsync();

        await Assert.That(projected.Name).IsEqualTo("Naming");
    }

    [Test]
    public async Task Overloads_with_different_sources_have_their_own_expressions()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        database.Context.Departments.Add(new Department { Name = "Naming" });
        await database.Context.SaveChangesAsync();

        var departments = await database.Context.Departments.Select(OverloadMapper.ToDtoDepartmentExpression()).ToListAsync();
        var employees = database.Context.Employees.Select(OverloadMapper.ToDtoEmployeeExpression()).ToQueryString();

        await Assert.That(departments.Select(department => department.Name)).Contains("Naming");
        await Assert.That(employees).Contains("FirstName");
    }
}
