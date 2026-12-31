using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

public class CalculatedPropertyTests
{
    [Test]
    public async Task Database_query_does_not_load_the_whole_object()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new CalculatedContext(new DbContextOptionsBuilder<CalculatedContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        context.Add(new CalculatedInvoice
        {
            Id = 1, Secret = "x", Customer = new() { Id = 1, First = "Ada", Last = "Lovelace" },
            Lines = [new() { Id = 1, Price = 2, Quantity = 3 }, new() { Id = 2, Price = 5, Quantity = 1 }]
        });
        context.Add(new CalculatedInvoice { Id = 2, Secret = "y" });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var query = context.Invoices.OrderBy(invoice => invoice.Id).Select(CalculatedMapper.MapExpression());
        var result = await query.ToListAsync();

        await Assert.That(query.ToQueryString()).DoesNotContain("Secret");
        await Assert.That(result.Select(dto => dto.Customer)).IsEquivalentTo(["Ada Lovelace", null]);
        await Assert.That(result.Select(dto => dto.Total)).IsEquivalentTo([11d, 0d]);
        await Assert.That(await context.Invoices.Where(CalculatedMapper.IsLargeExpression()).Select(invoice => invoice.Id).ToListAsync()).IsEquivalentTo([1]);

        // The method and the expression give the same result.
        var loaded = await context.Invoices.Include(invoice => invoice.Lines).Include(invoice => invoice.Customer).OrderBy(invoice => invoice.Id).ToListAsync();
        await Assert.That(loaded.Select(CalculatedMapper.Map).Select(dto => (dto.Customer, dto.Total)))
            .IsEquivalentTo(result.Select(dto => (dto.Customer, dto.Total)));
    }

    [Test]
    public async Task Property_that_calculates_a_value_from_a_field_is_translated()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new AlbumContext(new DbContextOptionsBuilder<AlbumContext>().UseSqlite(connection).Options);
        await context.Database.EnsureCreatedAsync();
        var album = new Album { Id = 1, Secret = "x" };
        album.Rename("Trip");
        album.Add(new() { Id = 1, Url = "a.png" });
        album.Add(new() { Id = 2, Url = "b.png", IsThumbnail = true });
        var empty = new Album { Id = 2, Secret = "y" };
        empty.Rename("Empty");
        context.AddRange(album, empty);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var query = context.Albums.OrderBy(item => item.Id).Select(AlbumMapper.MapExpression());
        var result = await query.ToListAsync();

        await Assert.That(query.ToQueryString()).DoesNotContain("Secret");
        await Assert.That(result.Select(dto => dto.ThumbnailUrl)).IsEquivalentTo(["b.png", null]);
        await Assert.That(result.Select(dto => dto.PhotoCount)).IsEquivalentTo([2, 0]);
        // EF Core maps these properties through their backing fields, so they stay in the expression.
        await Assert.That(result.Select(dto => dto.Name)).IsEquivalentTo(["Trip", "Empty"]);
        await Assert.That(result.Select(dto => dto.TagCount)).IsEquivalentTo([0, 0]);
        await Assert.That(await context.Albums.Where(AlbumMapper.HasThumbnailExpression()).Select(item => item.Id).ToListAsync()).IsEquivalentTo([1]);

        var loaded = await context.Albums.Include(item => item.Photos).OrderBy(item => item.Id).ToListAsync();
        await Assert.That(loaded.Select(AlbumMapper.Map).Select(dto => (dto.ThumbnailUrl, dto.PhotoCount)))
            .IsEquivalentTo(result.Select(dto => (dto.ThumbnailUrl, dto.PhotoCount)));
    }
}

public class AlbumContext(DbContextOptions<AlbumContext> options) : DbContext(options)
{
    public DbSet<Album> Albums => Set<Album>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Album>().Property(album => album.Name);
}

public class Album
{
    private readonly List<AlbumPhoto> _photos = [];
    private List<AlbumTag>? _tags;
    private string? _name;

    public int Id { get; set; }
    public string? Secret { get; set; }
    public string Name => _name ?? "";
    public IReadOnlyList<AlbumPhoto> Photos => _photos;
    public ICollection<AlbumTag> Tags => _tags ??= [];
    public string? ThumbnailUrl => _photos.FirstOrDefault(photo => photo.IsThumbnail)?.Url;
    public int PhotoCount { get { return _photos.Count; } }

    public void Rename(string name) => _name = name;
    public void Add(AlbumPhoto photo) => _photos.Add(photo);
}

public class AlbumPhoto
{
    public int Id { get; set; }
    public string Url { get; set; } = "";
    public bool IsThumbnail { get; set; }
}

public class AlbumTag
{
    public int Id { get; set; }
}

public class AlbumDto
{
    public string? Name { get; set; }
    public string? ThumbnailUrl { get; set; }
    public int PhotoCount { get; set; }
    public int TagCount { get; set; }
}

public static partial class AlbumMapper
{
    [Projectable]
    public static AlbumDto Map(Album album) => new()
    {
        Name = album.Name, ThumbnailUrl = album.ThumbnailUrl, PhotoCount = album.PhotoCount, TagCount = album.Tags.Count
    };

    [Projectable]
    public static bool HasThumbnail(Album album) => album.ThumbnailUrl != null;
}

public class CalculatedContext(DbContextOptions<CalculatedContext> options) : DbContext(options)
{
    public DbSet<CalculatedInvoice> Invoices => Set<CalculatedInvoice>();
}

public class CalculatedInvoice
{
    public int Id { get; set; }
    public string? Secret { get; set; }
    public CalculatedCustomer? Customer { get; set; }
    public List<CalculatedLine> Lines { get; set; } = [];
    public double Total => Lines.Sum(line => line.Total);
    public bool IsLarge { get { return Total > 10; } }
}

public class CalculatedCustomer
{
    public int Id { get; set; }
    public string First { get; set; } = "";
    public string Last { get; set; } = "";
    public string FullName => $"{First} {Last}";
}

public class CalculatedLine
{
    public int Id { get; set; }
    public double Price { get; set; }
    public int Quantity { get; set; }
    public double Total => Price * Quantity;
}

public class CalculatedDto
{
    public string? Customer { get; set; }
    public double Total { get; set; }
}

public static partial class CalculatedMapper
{
    [Projectable]
    public static CalculatedDto Map(CalculatedInvoice invoice) => new() { Customer = invoice.Customer?.FullName, Total = invoice.Total };

    [Projectable]
    public static bool IsLarge(CalculatedInvoice invoice) => invoice.IsLarge;
}
