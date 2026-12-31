using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class OrdinaryTypeHelperTests
{
    [Test]
    public async Task Query_reads_only_the_columns_used_by_a_helper_of_an_ordinary_class()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new HelperTokenContext(new DbContextOptionsBuilder<HelperTokenContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Add(new HelperToken { Name = "ci", TokenHash = "secret", Paused = true });
        await context.SaveChangesAsync();

        var query = context.Tokens.Select(HelperTokenMapper.MapExpression());
        var result = await query.SingleAsync();

        await Assert.That(query.ToQueryString()).DoesNotContain("TokenHash");
        await Assert.That(result.Name).IsEqualTo("ci");
        await Assert.That(result.Settings!.Paused).IsTrue();
        await Assert.That(await query.CountAsync(token => token.Settings!.Paused)).IsEqualTo(1);
    }

    [Test]
    public async Task Update_keeps_the_nested_object_created_by_a_helper()
    {
        var settings = new HelperSettings();
        var target = new HelperTokenDto { Settings = settings };

        HelperTokenMapper.Map(new HelperToken { Name = "ci", Paused = true }, target);

        await Assert.That(target.Settings).IsSameReferenceAs(settings);
        await Assert.That(settings.Paused).IsTrue();
    }
}

public class HelperTokenContext(DbContextOptions<HelperTokenContext> options) : DbContext(options)
{
    public DbSet<HelperToken> Tokens => Set<HelperToken>();
}

public class HelperToken
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public bool Paused { get; set; }
}

public class HelperTokenDto
{
    public string Name { get; set; } = "";
    public HelperSettings? Settings { get; set; }
}

// Not a mapper: neither static, nor partial, nor marked with an attribute.
public class HelperSettings
{
    public bool Paused { get; set; }

    public static HelperSettings From(HelperToken token) => new() { Paused = token.Paused };
}

public static partial class HelperTokenMapper
{
    [Projectable, Updatable]
    public static HelperTokenDto Map(HelperToken token) => new() { Name = token.Name, Settings = HelperSettings.From(token) };
}
