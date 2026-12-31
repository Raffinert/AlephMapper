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
