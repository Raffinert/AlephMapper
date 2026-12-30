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
    public string? CityStartingWithL { get; set; }
}

public class NullPolicyDepartmentDto
{
    public int Id { get; set; }
    public string? Name { get; set; }
}

public class CountsDto
{
    public int Id { get; set; }
    public int? Subordinates { get; set; }
    public bool? AnySubordinates { get; set; }
    public int? BirthYear { get; set; }
    public bool? ManagerHasBirthDate { get; set; }
}

public class CountsCopyDto : CountsDto;

public class EmployeeCopy
{
    public int Id { get; set; }
    public DateTime? BirthDate { get; set; }
    public Employee? Manager { get; set; }
}

[Projectable]
public static partial class NullPolicyMapper
{
    public static bool ManagerHasNoSubordinates(Employee employee) => employee.Manager?.Subordinates.Count() == 0;

    public static bool ManagerHasSubordinates(Employee employee) => employee.Manager?.Subordinates.Any() ?? true;

    public static bool ManagerHasNoAddress(Employee employee) => employee.Manager?.Addresses.Any() == false;

    public static bool ManagerNameDoesNotMatch(Employee employee) => employee.Manager?.FirstName.StartsWith("F") == false;

    public static bool ManagerHasNoBirthDate(Employee employee) => employee.Manager != null && employee.Manager.BirthDate == null;

    public static bool ManagerWasBornBefore2000(Employee employee) => employee.Manager?.BirthDate?.Year < 2000;

    public static bool WasNotBornIn1990(Employee employee) => employee.BirthDate?.Year != 1990;

    [Adapt(typeof(EmployeeCopy), typeof(CountsCopyDto), Name = "MapCountsCopy")]
    public static CountsDto MapCounts(Employee employee) => new()
    {
        Id = employee.Id,
        Subordinates = employee.Manager?.Subordinates.Count(),
        AnySubordinates = employee.Manager?.Subordinates.Any(),
        BirthYear = employee.BirthDate?.Year,
        ManagerHasBirthDate = employee.Manager == null ? null : employee.Manager.BirthDate != null
    };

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
        CityStartingWithL = employee.Addresses.Where(address => address.City.StartsWith("L")).OrderBy(address => Math.Abs(address.Id)).FirstOrDefault()?.City,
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

/// <summary>EF Core removes a null check that is followed only by properties, although these two are never NULL in SQL.</summary>
[Projectable]
public static partial class EfCoreLimitationMapper
{
    public static int? SubordinateCount(Employee employee) => employee.Manager?.Subordinates.Count;

    public static bool? HasBirthDate(Employee employee) => employee.Manager?.BirthDate.HasValue;
}

public class NullConditionalPolicyTests
{
    /// <summary>If this fails after an update of EF Core, the limitation in docs/advanced-usage.md is fixed.</summary>
    [Test]
    public async Task Known_limitation_EF_Core_removes_the_null_check_before_Count_and_HasValue()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var id = await AddEmployeeWithoutDepartment(database.Context);
        var query = database.Context.Employees.Where(employee => employee.Id == id);
        var employee = await query.SingleAsync();

        await Assert.That(EfCoreLimitationMapper.SubordinateCountExpression().Compile()(employee)).IsNull();
        await Assert.That(EfCoreLimitationMapper.HasBirthDateExpression().Compile()(employee)).IsNull();
        await Assert.That(await query.Select(EfCoreLimitationMapper.SubordinateCountExpression()).SingleAsync()).IsEqualTo(0);
        await Assert.That(await query.Select(EfCoreLimitationMapper.HasBirthDateExpression()).SingleAsync()).IsEqualTo(false);
    }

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
    public async Task Counts_calls_and_dates_match_the_original_methods()
    {
        await using var database = await SqliteTestDatabase.CreateAsync();
        var born = new DateTime(1990, 5, 1);
        database.Context.Employees.AddRange(
            new Employee { FirstName = "No", LastName = "Manager", Email = "1@example.test", BirthDate = born },
            new Employee
            {
                FirstName = "Has",
                LastName = "Manager",
                Email = "2@example.test",
                Manager = new Employee { FirstName = "First", LastName = "Boss", Email = "3@example.test", BirthDate = born }
            },
            new Employee
            {
                FirstName = "Other",
                LastName = "Manager",
                Email = "4@example.test",
                Manager = new Employee { FirstName = "Second", LastName = "Boss", Email = "5@example.test" }
            });
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        var context = database.Context;
        var employees = await context.Employees
            .Include(employee => employee.Manager!.Subordinates)
            .Include(employee => employee.Manager!.Addresses)
            .OrderBy(employee => employee.Id)
            .ToListAsync();

        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.ManagerHasSubordinatesExpression()),
            employees.Where(NullPolicyMapper.ManagerHasSubordinates));
        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.ManagerHasNoAddressExpression()),
            employees.Where(NullPolicyMapper.ManagerHasNoAddress));
        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.ManagerNameDoesNotMatchExpression()),
            employees.Where(NullPolicyMapper.ManagerNameDoesNotMatch));
        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.ManagerHasNoBirthDateExpression()),
            employees.Where(NullPolicyMapper.ManagerHasNoBirthDate));
        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.ManagerWasBornBefore2000Expression()),
            employees.Where(NullPolicyMapper.ManagerWasBornBefore2000));
        await AssertSameEmployees(context.Employees.Where(NullPolicyMapper.WasNotBornIn1990Expression()),
            employees.Where(NullPolicyMapper.WasNotBornIn1990));

        // Every manager has a subordinate, so only employees without a manager could be returned by mistake.
        await Assert.That(employees.Any(NullPolicyMapper.ManagerHasNoSubordinates)).IsFalse();
        await Assert.That(await context.Employees.AnyAsync(NullPolicyMapper.ManagerHasNoSubordinatesExpression())).IsFalse();

        var expected = JsonSerializer.Serialize(employees.Select(NullPolicyMapper.MapCounts));
        var projected = await context.Employees.OrderBy(employee => employee.Id)
            .Select(NullPolicyMapper.MapCountsExpression()).ToListAsync();
        await Assert.That(JsonSerializer.Serialize(projected)).IsEqualTo(expected);
        await Assert.That(JsonSerializer.Serialize(employees.Select(NullPolicyMapper.MapCountsExpression().Compile())))
            .IsEqualTo(expected);

        var copies = employees.Select(employee =>
            new EmployeeCopy { Id = employee.Id, BirthDate = employee.BirthDate, Manager = employee.Manager }).ToList();
        await Assert.That(JsonSerializer.Serialize(copies.Select(copy => NullPolicyMapper.MapCountsCopy(copy))))
            .IsEqualTo(expected);
        await Assert.That(JsonSerializer.Serialize(copies.Select(NullPolicyMapper.MapCountsCopy().Compile())))
            .IsEqualTo(expected);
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
        await Assert.That(first.CityStartingWithL).IsEqualTo("Lviv");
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
