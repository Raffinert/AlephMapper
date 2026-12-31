using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class BlockBodyTests
{
    [Test]
    public async Task Companions_give_the_same_result_as_the_method()
    {
        PatternRow?[] rows =
        [
            null,
            new() { Id = 1, Kind = PatternKind.First, Name = "one", Items = [new() { Value = 5 }] },
            new() { Id = 2, Kind = PatternKind.Second, Name = "two", Date = new DateTime(2026, 1, 2), Parent = new() { Name = "parent" } },
            new() { Id = 3, Kind = PatternKind.Second }
        ];

        foreach (var row in rows)
        {
            await Assert.That(BlockMapper.MapExpression().Compile()(row)).IsEquivalentTo(BlockMapper.Map(row));
            if (row is not null)
                await Assert.That(BlockMapper.Map(row, new PatternDto())).IsEquivalentTo(BlockMapper.Map(row));
        }

        await Assert.That(() => BlockMapper.StrictExpression().Compile()(null!)).Throws<ArgumentNullException>();
        await Assert.That(BlockMapper.StrictExpression().Compile()(rows[1]!)).IsEqualTo("one");
    }

    [Test]
    public async Task Database_query_reads_only_the_used_columns()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new PatternContext(new DbContextOptionsBuilder<PatternContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Add(new PatternRow { Id = 1, Kind = PatternKind.Second, Name = "one", Unused = "x", Parent = new() { Id = 2, Name = "parent" } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var query = context.Rows.Where(row => row.Id == 1).Select(BlockMapper.MapExpression());

        await Assert.That(query.ToQueryString()).DoesNotContain("Unused");
        await Assert.That((await query.SingleAsync())!.Parent).IsEqualTo("parent");
        await Assert.That(await context.Rows.Where(row => row.Id == 1).Select(BlockMapper.StrictExpression()).SingleAsync()).IsEqualTo("one");
    }
}

public static partial class BlockMapper
{
    [Projectable]
    [Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
    public static PatternDto? Map(PatternRow? row)
    {
        if (row == null)
        {
            return null;
        }

        var parent = row.Parent;
        var values = row.Items?.Select(item => item.Value).ToList();
        var dto = new PatternDto
        {
            Kind = Describe(row.Kind),
            Parent = parent == null ? "none" : parent.Name,
            Year = GetYear(row.Date) ?? -1,
            Values = values
        };
        return dto;
    }

    [Projectable]
    public static string? Strict(PatternRow row)
    {
        if (row is null) throw new ArgumentNullException(nameof(row));
        return row.Name;
    }

    private static string Describe(PatternKind kind)
    {
        if (kind == PatternKind.First) return "first";
        else if (kind == PatternKind.Second) return "second";
        else return "other";
    }

    private static int? GetYear(DateTime? date)
    {
        if (date is not { } value) return null;
        var year = value.Year;
        return year;
    }
}
