using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

[Projectable(Naming = ExpressionNaming.SameName)]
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
}
