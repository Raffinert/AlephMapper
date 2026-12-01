using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

// Entities with EF Core owned types (OwnsOne / nested OwnsOne / OwnsMany) updated in place
// through Updatable mappers, then persisted with SaveChanges and read back.

public class OwnedGeo
{
    public double Lat { get; set; }
    public double Lng { get; set; }
}

public class OwnedAddress
{
    public string? Street { get; set; }
    public string? City { get; set; }
    public OwnedGeo? Geo { get; set; }
}

public class OwnedMoney
{
    public decimal Amount { get; init; }
    public string Currency { get; init; } = "";
}

public class OwnedPhone
{
    public string? Number { get; set; }
}

// Constructor-bound owned record: can only be replaced, never updated in place.
public record OwnedTag(string Code, int Level);

// EF Core complex types (ComplexProperty): a class and a struct.
public class OwnedLocation
{
    public string? Country { get; set; }
    public string? Region { get; set; }
}

public struct OwnedDimensions
{
    public int Width { get; set; }
    public int Height { get; set; }
}

public class OwnedCustomer
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public OwnedAddress? Address { get; set; }
    public OwnedAddress? Billing { get; set; }
    public OwnedMoney? Credit { get; set; }
    public List<OwnedPhone> Phones { get; set; } = [];
    public OwnedTag? Tag { get; set; }
    public OwnedLocation Location { get; set; } = new();
    public OwnedDimensions Dimensions { get; set; }
}

public class OwnedCustomerDto
{
    public string? Name { get; set; }
    public string? Street { get; set; }
    public string? City { get; set; }
    public double Lat { get; set; }
    public double Lng { get; set; }
    public decimal Credit { get; set; }
    public List<string> Phones { get; set; } = [];
}

[Updatable]
public static partial class OwnedCustomerUpdater
{
    public static OwnedCustomer Map(OwnedCustomerDto dto) => new OwnedCustomer
    {
        Name = dto.Name,
        Address = new OwnedAddress
        {
            Street = dto.Street,
            City = dto.City,
            Geo = new OwnedGeo { Lat = dto.Lat, Lng = dto.Lng }
        },
        Billing = new OwnedAddress { Street = dto.Street, City = dto.City },
        Credit = new OwnedMoney { Amount = dto.Credit, Currency = "EUR" },
    };
}

[Updatable]
public static partial class OwnedCustomerExtrasUpdater
{
    public static OwnedCustomer Map(OwnedCustomerDto dto) => new OwnedCustomer
    {
        Name = dto.Name,
        Tag = new OwnedTag(dto.City ?? "", (int)dto.Credit),
        Location = new OwnedLocation { Country = dto.City, Region = dto.Street },
        Dimensions = new OwnedDimensions { Width = (int)dto.Lat, Height = (int)dto.Lng },
    };
}

[Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
public static partial class OwnedCustomerCollectionUpdater
{
    public static OwnedCustomer Map(OwnedCustomerDto dto) => new OwnedCustomer
    {
        Name = dto.Name,
        Phones = dto.Phones.Select(number => new OwnedPhone { Number = number }).ToList(),
    };
}

public class OwnedEntityDbContext(DbContextOptions<OwnedEntityDbContext> options) : DbContext(options)
{
    public DbSet<OwnedCustomer> Customers => Set<OwnedCustomer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OwnedCustomer>(entity =>
        {
            entity.HasKey(customer => customer.Id);
            // Address is table-split into the Customers table; its nested Geo needs its own table.
            entity.OwnsOne(customer => customer.Address, address => address.OwnsOne(a => a.Geo, geo => geo.ToTable("CustomerAddressGeo")));
            entity.OwnsOne(customer => customer.Billing, billing =>
            {
                billing.ToTable("CustomerBilling");
                billing.OwnsOne(b => b.Geo);
            });
            entity.OwnsOne(customer => customer.Credit, credit => credit.Property(c => c.Amount).HasPrecision(18, 2));
            // SQLite only generates values for single-column keys.
            entity.OwnsMany(customer => customer.Phones, phones => phones.HasKey("Id"));
            entity.OwnsOne(customer => customer.Tag);
            entity.ComplexProperty(customer => customer.Location);
            entity.ComplexProperty(customer => customer.Dimensions);
        });
    }
}

public class UpdatableOwnedEntityTests
{
    private SqliteConnection _connection = null!;

    [Before(Test)]
    public async Task SetupDatabase()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        await using var context = CreateContext();
        await context.Database.EnsureCreatedAsync();
    }

    [After(Test)]
    public async Task CleanupDatabase() => await _connection.DisposeAsync();

    private OwnedEntityDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OwnedEntityDbContext>().UseSqlite(_connection).Options);

    private static OwnedCustomerDto CreateDto() => new()
    {
        Name = "New name",
        Street = "New street",
        City = "New city",
        Lat = 50.45,
        Lng = 30.52,
        Credit = 250m,
        Phones = ["+380-1", "+380-2"]
    };

    private async Task SeedAsync(OwnedCustomer customer)
    {
        await using var context = CreateContext();
        context.Customers.Add(customer);
        await context.SaveChangesAsync();
    }

    private async Task<OwnedCustomer> ReloadAsync(int id)
    {
        await using var context = CreateContext();
        return await context.Customers.AsNoTracking().SingleAsync(customer => customer.Id == id);
    }

    [Test]
    public async Task Existing_owned_entities_are_updated_in_place_and_persisted()
    {
        await SeedAsync(new OwnedCustomer
        {
            Id = 1,
            Name = "Old name",
            Address = new OwnedAddress { Street = "Old street", City = "Old city", Geo = new OwnedGeo { Lat = 1, Lng = 2 } },
            Billing = new OwnedAddress { Street = "Old billing", City = "Old city" },
            Credit = new OwnedMoney { Amount = 10m, Currency = "USD" },
            Phones = [new OwnedPhone { Number = "old" }]
        });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 1);
            var address = customer.Address;
            var geo = customer.Address!.Geo;
            var billing = customer.Billing;

            var result = OwnedCustomerUpdater.Map(CreateDto(), customer);

            await Assert.That(result).IsSameReferenceAs(customer);
            await Assert.That(customer.Address).IsSameReferenceAs(address);
            await Assert.That(customer.Address!.Geo).IsSameReferenceAs(geo);
            await Assert.That(customer.Billing).IsSameReferenceAs(billing);

            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(1);
        await Assert.That(reloaded.Name).IsEqualTo("New name");
        await Assert.That(reloaded.Address!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Address.City).IsEqualTo("New city");
        await Assert.That(reloaded.Address.Geo!.Lat).IsEqualTo(50.45);
        await Assert.That(reloaded.Address.Geo.Lng).IsEqualTo(30.52);
        await Assert.That(reloaded.Billing!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Credit!.Amount).IsEqualTo(250m);
        await Assert.That(reloaded.Credit.Currency).IsEqualTo("EUR");
        // Collections are skipped by default.
        await Assert.That(reloaded.Phones.Select(p => p.Number)).IsEquivalentTo(["old"]);
    }

    [Test]
    public async Task Missing_owned_entities_are_created_and_persisted()
    {
        await SeedAsync(new OwnedCustomer { Id = 2, Name = "Old name" });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 2);
            await Assert.That(customer.Address).IsNull();
            await Assert.That(customer.Billing).IsNull();

            OwnedCustomerUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(2);
        await Assert.That(reloaded.Address!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Address.Geo!.Lat).IsEqualTo(50.45);
        await Assert.That(reloaded.Billing!.City).IsEqualTo("New city");
        await Assert.That(reloaded.Credit!.Amount).IsEqualTo(250m);
    }

    [Test]
    public async Task Existing_owner_without_nested_owned_entity_gets_it_created_and_persisted()
    {
        await SeedAsync(new OwnedCustomer
        {
            Id = 3,
            Address = new OwnedAddress { Street = "Old street" }
        });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 3);
            var address = customer.Address;

            OwnedCustomerUpdater.Map(CreateDto(), customer);

            await Assert.That(customer.Address).IsSameReferenceAs(address);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(3);
        await Assert.That(reloaded.Address!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Address.Geo!.Lng).IsEqualTo(30.52);
    }

    [Test]
    public async Task Owned_collections_are_replaced_and_persisted_with_update_policy()
    {
        await SeedAsync(new OwnedCustomer
        {
            Id = 4,
            Phones = [new OwnedPhone { Number = "old-1" }, new OwnedPhone { Number = "old-2" }, new OwnedPhone { Number = "old-3" }]
        });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 4);

            OwnedCustomerCollectionUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(4);
        await Assert.That(reloaded.Name).IsEqualTo("New name");
        await Assert.That(reloaded.Phones.Select(p => p.Number)).IsEquivalentTo(["+380-1", "+380-2"]);
    }

    [Test]
    public async Task Detached_entity_updated_and_attached_persists_owned_values()
    {
        await SeedAsync(new OwnedCustomer
        {
            Id = 5,
            Name = "Old name",
            Address = new OwnedAddress { Street = "Old street", Geo = new OwnedGeo { Lat = 1 } },
            Billing = new OwnedAddress { Street = "Old billing" },
            Credit = new OwnedMoney { Amount = 1m, Currency = "USD" }
        });

        var detached = await ReloadAsync(5);
        OwnedCustomerUpdater.Map(CreateDto(), detached);

        await using (var context = CreateContext())
        {
            context.Customers.Update(detached);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(5);
        await Assert.That(reloaded.Address!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Address.Geo!.Lat).IsEqualTo(50.45);
        await Assert.That(reloaded.Billing!.Street).IsEqualTo("New street");
        await Assert.That(reloaded.Credit!.Currency).IsEqualTo("EUR");
    }

    [Test]
    public async Task Constructor_bound_owned_records_and_complex_types_are_persisted()
    {
        await SeedAsync(new OwnedCustomer
        {
            Id = 6,
            Name = "Old name",
            Tag = new OwnedTag("old", 1),
            Location = new OwnedLocation { Country = "Old country", Region = "Old region" },
            Dimensions = new OwnedDimensions { Width = 1, Height = 1 }
        });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 6);
            var location = customer.Location;

            OwnedCustomerExtrasUpdater.Map(CreateDto(), customer);

            await Assert.That(customer.Location).IsSameReferenceAs(location);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(6);
        await Assert.That(reloaded.Name).IsEqualTo("New name");
        await Assert.That(reloaded.Tag).IsEqualTo(new OwnedTag("New city", 250));
        await Assert.That(reloaded.Location.Country).IsEqualTo("New city");
        await Assert.That(reloaded.Location.Region).IsEqualTo("New street");
        await Assert.That(reloaded.Dimensions.Width).IsEqualTo(50);
        await Assert.That(reloaded.Dimensions.Height).IsEqualTo(30);
    }

    [Test]
    public async Task Missing_constructor_bound_owned_record_is_created_and_persisted()
    {
        await SeedAsync(new OwnedCustomer { Id = 7 });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 7);
            OwnedCustomerExtrasUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(7);
        await Assert.That(reloaded.Tag).IsEqualTo(new OwnedTag("New city", 250));
        await Assert.That(reloaded.Location.Country).IsEqualTo("New city");
    }
}
