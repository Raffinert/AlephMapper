using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace AlephMapper.IntegrationTests;

// The DTOs declare their own projections instead of using a separate static mapper class.

public abstract record DtoProjectionBase
{
    public int Id { get; init; }
}

public partial record DepartmentProjectionDto : DtoProjectionBase
{
    public string Name { get; init; } = string.Empty;

    public static Expression<Func<Department?, DepartmentProjectionDto?>> GetProjection()
    {
        return GetProjectionExpression();
    }

    [Projectable]
    public static DepartmentProjectionDto? GetProjection(Department? entity)
    {
        return entity == null ? null : new DepartmentProjectionDto
        {
            Id = entity.Id,
            Name = entity.Name ?? string.Empty,
        };
    }
}

public partial record EmployeeProjectionDto : DtoProjectionBase
{
    public string FirstName { get; init; } = string.Empty;
    public DepartmentProjectionDto? Department { get; init; }

    [Projectable]
    public static EmployeeProjectionDto GetProjection(Employee entity)
    {
        return new EmployeeProjectionDto
        {
            Id = entity.Id,
            FirstName = entity.FirstName,
            Department = DepartmentProjectionDto.GetProjection(entity.Department),
        };
    }
}

public class DtoProjectionTests
{
    [Test]
    public async Task Projection_declared_on_a_record_matches_the_original_method()
    {
        var department = new Department { Id = 3, Name = "Research" };
        var projection = DepartmentProjectionDto.GetProjection().Compile();

        await Assert.That(projection(department)).IsEqualTo(DepartmentProjectionDto.GetProjection(department));
        await Assert.That(projection(null)).IsNull();
    }

    [Test]
    public async Task Nested_record_projections_are_translated_by_ef_core()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var query = database.Context.Employees
            .Where(employee => employee.Id == 1)
            .Select(EmployeeProjectionDto.GetProjectionExpression());

        var employee = await query.SingleAsync();

        await Assert.That(employee.FirstName).IsEqualTo("John");
        await Assert.That(employee.Department!.Name).IsEqualTo("Engineering");
        // Only the mapped columns are selected, so the projection was translated rather than run on the client.
        await Assert.That(query.ToQueryString()).DoesNotContain("LastName");
    }
}
