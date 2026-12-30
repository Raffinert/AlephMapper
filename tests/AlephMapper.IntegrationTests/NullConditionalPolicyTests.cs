using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class NullPolicyDto
{
    public int Id { get; set; }
    public int? DepartmentId { get; set; }
    public NullPolicyDepartmentDto? Department { get; set; }
}

public class FirstItemDto
{
    public int Id { get; set; }
    public string? City { get; set; }
    public int? AddressId { get; set; }
    public NullPolicyDepartmentDto? Address { get; set; }
    public string? SubordinateDepartment { get; set; }
}

public class NullPolicyDepartmentDto
{
    public int Id { get; set; }
    public string? Name { get; set; }
}

[Projectable]
public static partial class NullPolicyMapper
{
    public static bool ManagerIsInEngineering(Employee employee) => employee.Manager?.Department?.Name == "Engineering";

    public static bool HasNoDepartment(Employee employee) => employee.Department?.Id == null;

    public static bool HasDepartmentId(Employee employee) => (employee.Department?.Id ?? 0) > 0;

    public static bool IsNotInFirstDepartment(Employee employee) => employee.Department?.Id != 1;

    public static NullPolicyDto Map(Employee employee) => new()
    {
        Id = employee.Id,
        DepartmentId = employee.Department?.Id,
        Department = employee.Department?.ToPolicyDto()
    };

    public static FirstItemDto MapFirst(Employee employee) => new()
    {
        Id = employee.Id,
        City = employee.Addresses.OrderBy(address => address.Id).FirstOrDefault()?.City,
        AddressId = employee.Addresses.OrderBy(address => address.Id).FirstOrDefault()?.Id,
        Address = employee.Addresses.OrderBy(address => address.Id).FirstOrDefault()?.ToAddressDto(),
        SubordinateDepartment = employee.Subordinates.OrderBy(other => other.Id).FirstOrDefault()?.Department?.Name
    };

    public static NullPolicyDepartmentDto ToAddressDto(this EmployeeAddress address) => new()
    {
        Id = address.Id,
        Name = address.City
    };

    public static NullPolicyDepartmentDto ToPolicyDto(this Department department) => new()
    {
        Id = department.Id,
        Name = department.Name
    };
}

public class NullConditionalPolicyTests
{
    [Test]
    public async Task Predicate_is_translated_without_a_null_check_and_matches_the_original()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        await AddEmployeeWithoutDepartment(database.Context);
        var employees = await database.Context.Employees
            .Include(employee => employee.Department)
            .Include(employee => employee.Manager!.Department)
            .ToListAsync();

        var query = database.Context.Employees.Where(NullPolicyMapper.ManagerIsInEngineeringExpression());

        await Assert.That(query.ToQueryString()).DoesNotContain("CASE");
        await AssertSameEmployees(query, employees.Where(NullPolicyMapper.ManagerIsInEngineering));
        await AssertSameEmployees(
            database.Context.Employees.Where(NullPolicyMapper.HasNoDepartmentExpression()),
            employees.Where(NullPolicyMapper.HasNoDepartment));
        await AssertSameEmployees(
            database.Context.Employees.Where(NullPolicyMapper.HasDepartmentIdExpression()),
            employees.Where(NullPolicyMapper.HasDepartmentId));
        await AssertSameEmployees(
            database.Context.Employees.Where(NullPolicyMapper.IsNotInFirstDepartmentExpression()),
            employees.Where(NullPolicyMapper.IsNotInFirstDepartment));
    }

    [Test]
    public async Task Projection_returns_null_for_a_missing_nested_object()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var id = await AddEmployeeWithoutDepartment(database.Context);

        var result = await database.Context.Employees
            .Where(employee => employee.Id == id)
            .Select(NullPolicyMapper.MapExpression())
            .SingleAsync();

        await Assert.That(result.DepartmentId).IsNull();
        await Assert.That(result.Department).IsNull();
    }

    [Test]
    public async Task Projection_of_a_first_item_matches_the_original_method()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var id = await AddEmployeeWithoutDepartment(database.Context);
        var manager = new Employee
        {
            FirstName = "First",
            LastName = "Item",
            Email = "first@example.test",
            Addresses =
            {
                new EmployeeAddress { Street = "Main", City = "Kyiv", Country = "UA" },
                new EmployeeAddress { Street = "Second", City = "Lviv", Country = "UA" }
            },
            Subordinates =
            {
                new Employee
                {
                    FirstName = "Sub",
                    LastName = "Ordinate",
                    Email = "sub@example.test",
                    Department = new Department { Name = "First item" }
                }
            }
        };
        database.Context.Employees.Add(manager);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var employees = await database.Context.Employees
            .Include(employee => employee.Addresses)
            .Include(employee => employee.Subordinates).ThenInclude(employee => employee.Department)
            .AsNoTracking()
            .OrderBy(employee => employee.Id)
            .ToListAsync();

        var projected = await database.Context.Employees
            .OrderBy(employee => employee.Id)
            .Select(NullPolicyMapper.MapFirstExpression())
            .ToListAsync();

        var expected = JsonSerializer.Serialize(employees.Select(NullPolicyMapper.MapFirst));
        await Assert.That(JsonSerializer.Serialize(projected)).IsEqualTo(expected);
        await Assert.That(JsonSerializer.Serialize(employees.Select(NullPolicyMapper.MapFirstExpression().Compile())))
            .IsEqualTo(expected);
        await Assert.That(projected.Single(employee => employee.Id == id).Address).IsNull();
        var first = projected.Single(employee => employee.Id == manager.Id);
        await Assert.That(first.Address!.Name).IsEqualTo("Kyiv");
        await Assert.That(first.SubordinateDepartment).IsEqualTo("First item");
    }

    private static async Task<int> AddEmployeeWithoutDepartment(ComprehensiveTestDbContext context)
    {
        var employee = new Employee { FirstName = "No", LastName = "Department", Email = "none@example.test" };
        context.Employees.Add(employee);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return employee.Id;
    }

    private static async Task AssertSameEmployees(IQueryable<Employee> query, IEnumerable<Employee> expected)
    {
        var actualIds = await query.Select(employee => employee.Id).OrderBy(id => id).ToListAsync();
        var expectedIds = expected.Select(employee => employee.Id).OrderBy(id => id).ToList();

        await Assert.That(expectedIds).IsNotEmpty();
        await Assert.That(string.Join(",", actualIds)).IsEqualTo(string.Join(",", expectedIds));
    }
}
