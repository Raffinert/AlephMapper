using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class PatternAndThrowTests
{
    private static readonly PatternRow[] Rows =
    [
        new() { Id = 1, Kind = PatternKind.First, Active = true, Date = new DateTime(2026, 1, 2), Name = "one", Parent = new() { Id = 10, Name = "parent" }, Items = [new() { Value = 5 }] },
        new() { Id = 2, Kind = PatternKind.Second, Active = false, Confirmed = true, Name = "" },
        new() { Id = 3, Kind = PatternKind.Second, Confirmed = false }
    ];

    [Test]
    public async Task Expressions_give_the_same_result_as_the_methods()
    {
        foreach (var row in Rows)
        {
            await Assert.That(PatternMapper.MapExpression().Compile()(row)).IsEquivalentTo(PatternMapper.Map(row));
            await Assert.That(PatternMapper.DateOrDefaultExpression().Compile()(row)).IsEqualTo(PatternMapper.DateOrDefault(row));
        }
    }

    [Test]
    public async Task Throw_keeps_its_exception()
    {
        var unknown = new PatternRow { Kind = (PatternKind)7 };

        await Assert.That(() => PatternMapper.MapExpression().Compile()(unknown)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => PatternMapper.RequiredNameExpression().Compile()(new PatternRow())).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Database_query_throws_only_for_a_row_that_has_no_match()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new PatternContext(new DbContextOptionsBuilder<PatternContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.AddRange(Rows);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var query = context.Rows.Where(row => row.Id <= 3).OrderBy(row => row.Id).Select(PatternMapper.MapExpression());
        var result = await query.ToListAsync();

        await Assert.That(result.Select(dto => dto.Kind!)).IsEquivalentTo(["first", "second", "second"]);
        await Assert.That(result.Select(dto => dto.Active!)).IsEquivalentTo(["yes", "no", "no"]);
        await Assert.That(result.Select(dto => dto.Confirmed)).IsEquivalentTo([-1, 1, 0]);
        await Assert.That(result.Select(dto => dto.Parent!)).IsEquivalentTo(["parent", "none", "none"]);
        await Assert.That(result[0].Values).IsEquivalentTo([5]);
        await Assert.That(query.ToQueryString()).DoesNotContain("Unused");

        context.Add(new PatternRow { Id = 4, Kind = (PatternKind)7 });
        await context.SaveChangesAsync();
        await Assert.That(async () => await context.Rows.Where(PatternMapper.IsFirstExpression()).ToListAsync()).Throws<InvalidOperationException>();
        await Assert.That(async () => await context.Rows.Select(PatternMapper.MapExpression()).ToListAsync()).Throws<ArgumentOutOfRangeException>();
    }
}

public class PatternContext(DbContextOptions<PatternContext> options) : DbContext(options)
{
    public DbSet<PatternRow> Rows => Set<PatternRow>();
}

public enum PatternKind { First, Second }

public class PatternRow
{
    public int Id { get; set; }
    public PatternKind Kind { get; set; }
    public bool Active { get; set; }
    public bool? Confirmed { get; set; }
    public DateTime? Date { get; set; }
    public string? Name { get; set; }
    public string? Unused { get; set; }
    public PatternRow? Parent { get; set; }
    public List<PatternItem>? Items { get; set; }
}

public class PatternItem
{
    public int Id { get; set; }
    public int Value { get; set; }
}

public class PatternDto
{
    public string? Kind { get; set; }
    public string? Active { get; set; }
    public int Confirmed { get; set; }
    public string? Parent { get; set; }
    public int Year { get; set; }
    public List<int>? Values { get; set; }
}

public static partial class PatternMapper
{
    [Projectable]
    public static PatternDto Map(PatternRow row) => new()
    {
        Kind = row.Kind switch
        {
            PatternKind.First => "first",
            PatternKind.Second => "second",
            _ => throw new ArgumentOutOfRangeException(nameof(row), row.Kind, "Unknown kind")
        },
        Active = row.Active switch { true => "yes", false => "no" },
        Confirmed = row.Confirmed switch { true => 1, false => 0, null => -1 },
        Parent = row.Parent is { Name: { } name } ? name : "none",
        Year = row.Date is not { } date ? 0 : date.Year,
        Values = row.Items?.Select(item => item.Value)?.ToList()
    };

    [Projectable]
    public static DateTime? DateOrDefault(PatternRow row) => row.Date is not { } date ? null : date.AddDays(1);

    [Projectable]
    public static bool IsFirst(PatternRow row) => row.Kind switch { PatternKind.First => true, PatternKind.Second => false, _ => throw new InvalidOperationException() };

    [Projectable]
    public static string RequiredName(PatternRow row) => row.Name ?? throw new InvalidOperationException("No name");
}
