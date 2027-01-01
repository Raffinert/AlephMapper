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

    // The tests below prove the reasons for the attribute that docs/advanced-usage.md gives.

    [Test]
    public async Task Kept_method_gives_the_result_of_CSharp_instead_of_the_database()
    {
        await using var context = await CreateArticlesAsync();

        await Assert.That(await context.Articles.Select(KeptArticleMapper.InlinedHeadingExpression()).SingleAsync()).IsEqualTo("éA");
        await Assert.That(await context.Articles.Select(KeptArticleMapper.KeptHeadingExpression()).SingleAsync()).IsEqualTo("ÉA");
    }

    [Test]
    public async Task Kept_method_can_query_a_collection_that_EF_Core_cannot_translate()
    {
        await using var context = await CreateArticlesAsync();

        await Assert.That(async () => await context.Articles.Select(KeptArticleMapper.InlinedNamesExpression()).SingleAsync())
            .Throws<InvalidOperationException>();
        await Assert.That(await context.Articles.Select(KeptArticleMapper.KeptNamesExpression()).SingleAsync()).IsEqualTo("news");
    }

    [Test]
    public async Task Kept_method_that_receives_an_object_needs_Include_for_its_collection()
    {
        await using var context = await CreateArticlesAsync();
        var map = KeptArticleMapper.KeptNamesOfArticleExpression();

        await Assert.That(await context.Articles.AsNoTracking().Select(map).SingleAsync()).IsEqualTo("");
        await Assert.That(await context.Articles.AsNoTracking().Include(article => article.Tags).Select(map).SingleAsync()).IsEqualTo("news");
    }

    [Test]
    public async Task Kept_method_does_not_repeat_a_subquery()
    {
        await using var context = await CreateArticlesAsync();
        var inlined = context.Articles.Select(KeptArticleMapper.InlinedLevelExpression());
        var kept = context.Articles.Select(KeptArticleMapper.KeptLevelExpression());

        await Assert.That(await inlined.SingleAsync()).IsEqualTo("medium");
        await Assert.That(await kept.SingleAsync()).IsEqualTo("medium");
        await Assert.That(CountSums(inlined)).IsEqualTo(3);
        await Assert.That(CountSums(kept)).IsEqualTo(1);

        static int CountSums(IQueryable<string> query) => query.ToQueryString().Split("SUM(").Length - 1;
    }

    private static async Task<KeptArticleContext> CreateArticlesAsync()
    {
        // The in-memory database exists while the context keeps its connection open.
        var context = new KeptArticleContext(new DbContextOptionsBuilder<KeptArticleContext>().UseSqlite("DataSource=:memory:").Options);
        await context.Database.OpenConnectionAsync();
        await context.Database.EnsureCreatedAsync();
        context.Add(new KeptArticle { Title = "éa", Tags = [new() { Name = "news", Weight = 7 }, new() { Name = "draft", Weight = 8 }] });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return context;
    }
}

public class KeptArticleContext(DbContextOptions<KeptArticleContext> options) : DbContext(options)
{
    public DbSet<KeptArticle> Articles => Set<KeptArticle>();
}

public class KeptArticle
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public List<KeptTag> Tags { get; set; } = [];
}

public class KeptTag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Weight { get; set; }
}

public static class KeptArticleHelpers
{
    public static string InlinedHeading(string title) => title.ToUpper();

    [NotInlined]
    public static string KeptHeading(string title) => title.ToUpper();

    public static string InlinedNames(List<KeptTag> tags) =>
        string.Join(",", tags.Where(tag => tag.Name.Normalize() != "draft").Select(tag => tag.Name));

    [NotInlined]
    public static string KeptNames(List<KeptTag> tags) =>
        string.Join(",", tags.Where(tag => tag.Name.Normalize() != "draft").Select(tag => tag.Name));

    [NotInlined(SuppressFullLoadWarning = true)]
    public static string KeptNamesOfArticle(KeptArticle article) => KeptNames(article.Tags);

    public static string InlinedLevel(int weight) => weight > 100 ? "high" : weight > 10 ? "medium" : weight > 1 ? "low" : "none";

    [NotInlined]
    public static string KeptLevel(int weight) => weight > 100 ? "high" : weight > 10 ? "medium" : weight > 1 ? "low" : "none";
}

[Projectable]
public static partial class KeptArticleMapper
{
    public static string InlinedHeading(KeptArticle article) => KeptArticleHelpers.InlinedHeading(article.Title);
    public static string KeptHeading(KeptArticle article) => KeptArticleHelpers.KeptHeading(article.Title);
    public static string InlinedNames(KeptArticle article) => KeptArticleHelpers.InlinedNames(article.Tags);
    public static string KeptNames(KeptArticle article) => KeptArticleHelpers.KeptNames(article.Tags);
    public static string KeptNamesOfArticle(KeptArticle article) => KeptArticleHelpers.KeptNamesOfArticle(article);
    public static string InlinedLevel(KeptArticle article) => KeptArticleHelpers.InlinedLevel(article.Tags.Sum(tag => tag.Weight));
    public static string KeptLevel(KeptArticle article) => KeptArticleHelpers.KeptLevel(article.Tags.Sum(tag => tag.Weight));
}

public class NotInlinedDto
{
    public string Method { get; set; } = "";
    public string Extension { get; set; } = "";
    public string Property { get; set; } = "";
}

public static class NotInlinedHelpers
{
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
