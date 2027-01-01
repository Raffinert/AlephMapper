using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class NotInlinedTests
{
    [Test]
    public async Task Members_that_are_not_inlined_run_in_memory_with_the_whole_object()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new HelperTokenContext(new DbContextOptionsBuilder<HelperTokenContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Add(new HelperToken { Name = "ci", TokenHash = "secret" });
        await context.SaveChangesAsync();

        var query = context.Tokens.Select(NotInlinedMapper.MapExpression());
        var result = await query.SingleAsync();

        await Assert.That(result.Method).IsEqualTo("method CI");
        await Assert.That(result.Extension).IsEqualTo("extension CI");
        await Assert.That(result.Property).IsEqualTo("property CI");
        // The helpers could read any member.
        await Assert.That(query.ToQueryString()).Contains("TokenHash");
        await Assert.That(NotInlinedMapper.MapExpression().ToString()).Contains("Describe(");
    }
}

public class NotInlinedDto
{
    public string Method { get; set; } = "";
    public string Extension { get; set; } = "";
    public string Property { get; set; } = "";
}

public static class NotInlinedHelpers
{
    // SQLite cannot translate the format, so EF Core must run the helpers in memory.
    [NotInlined(SuppressFullLoadWarning = true)]
    public static string Describe(HelperToken token) => string.Format("method {0}", token.Name.ToUpperInvariant());

    extension(HelperToken token)
    {
        [NotInlined(SuppressFullLoadWarning = true)]
        public string Extend(string prefix) => string.Format("{0} {1}", prefix, token.Name.ToUpperInvariant());

        [NotInlined(SuppressFullLoadWarning = true)]
        public string Description => string.Format("property {0}", token.Name.ToUpperInvariant());
    }
}

public static partial class NotInlinedMapper
{
    [Projectable]
    public static NotInlinedDto Map(HelperToken token) => new()
    {
        Method = NotInlinedHelpers.Describe(token),
        Extension = token.Extend("extension"),
        Property = token.Description
    };
}
