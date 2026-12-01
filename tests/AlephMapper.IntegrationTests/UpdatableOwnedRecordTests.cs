using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace AlephMapper.IntegrationTests;

// EF Core owned types declared as C# records, updated through Updatable mappers.
// Records have value equality, and positional records only expose init-only members,
// so they exercise both the in-place and the replace path of Updatable.

// Record class with settable members: updated in place.
public record RecGeo
{
    public double Lat { get; set; }
    public double Lng { get; set; }
}

public record RecAddress
{
    public string? Street { get; set; }
    public string? City { get; set; }
    public RecGeo? Geo { get; set; }
}

// Positional record: init-only members, so it is always replaced.
public record RecMoney(decimal Amount, string Currency);

// Positional record with an extra settable member: still replaced because of the init-only member.
public record RecContact(string Email)
{
    public string? Phone { get; set; }
}

// Positional record struct as an EF complex type.
public record struct RecSize(int Width, int Height);

// Record class as an EF complex type.
public record RecLocation
{
    public string? Country { get; set; }
    public string? Region { get; set; }
}

public record RecPhone(string Number);

public class RecCustomer
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public RecAddress? Address { get; set; }
    public RecAddress? Billing { get; set; }
    public RecMoney? Credit { get; set; }
    public RecContact? Contact { get; set; }
    public RecSize Size { get; set; }
    public RecLocation Location { get; set; } = new();
    public List<RecPhone> Phones { get; set; } = [];
}

[Updatable]
public static partial class RecCustomerUpdater
{
    public static RecCustomer Map(OwnedCustomerDto dto) => new RecCustomer
    {
        Name = dto.Name,
        Address = new RecAddress
        {
            Street = dto.Street,
            City = dto.City,
            Geo = new RecGeo { Lat = dto.Lat, Lng = dto.Lng }
        },
        // Same values as Address: two owned records that are Equals() but must stay distinct instances.
        Billing = new RecAddress { Street = dto.Street, City = dto.City, Geo = new RecGeo { Lat = dto.Lat, Lng = dto.Lng } },
        Credit = new RecMoney(dto.Credit, "EUR"),
        Contact = new RecContact(dto.Name + "@mail.test") { Phone = dto.Phones.FirstOrDefault() },
        Size = new RecSize((int)dto.Lat, (int)dto.Lng),
        Location = new RecLocation { Country = dto.City, Region = dto.Street },
    };
}

[Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
public static partial class RecCustomerCollectionUpdater
{
    public static RecCustomer Map(OwnedCustomerDto dto) => new RecCustomer
    {
        Name = dto.Name,
        Phones = dto.Phones.Select(number => new RecPhone(number)).ToList(),
    };
}

public class OwnedRecordDbContext(DbContextOptions<OwnedRecordDbContext> options) : DbContext(options)
{
    public DbSet<RecCustomer> Customers => Set<RecCustomer>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RecCustomer>(entity =>
        {
            entity.HasKey(customer => customer.Id);
            entity.OwnsOne(customer => customer.Address, address => address.OwnsOne(a => a.Geo, geo => geo.ToTable("RecAddressGeo")));
            entity.OwnsOne(customer => customer.Billing, billing =>
            {
                billing.ToTable("RecBilling");
                billing.OwnsOne(b => b.Geo);
            });
            entity.OwnsOne(customer => customer.Credit, credit => credit.Property(c => c.Amount).HasPrecision(18, 2));
            entity.OwnsOne(customer => customer.Contact);
            entity.ComplexProperty(customer => customer.Size);
            entity.ComplexProperty(customer => customer.Location);
            entity.OwnsMany(customer => customer.Phones, phones => phones.HasKey("Id"));
        });
    }
}

public class UpdatableOwnedRecordTests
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

    private OwnedRecordDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OwnedRecordDbContext>().UseSqlite(_connection).Options);

    private static OwnedCustomerDto CreateDto() => new()
    {
        Name = "new",
        Street = "New street",
        City = "New city",
        Lat = 50.45,
        Lng = 30.52,
        Credit = 250m,
        Phones = ["+380-1", "+380-2"]
    };

    private static RecCustomer CreateExisting(int id) => new()
    {
        Id = id,
        Name = "old",
        Address = new RecAddress { Street = "Old street", City = "Old city", Geo = new RecGeo { Lat = 1, Lng = 2 } },
        Billing = new RecAddress { Street = "Old billing", City = "Old city", Geo = new RecGeo { Lat = 3, Lng = 4 } },
        Credit = new RecMoney(10m, "USD"),
        Contact = new RecContact("old@mail.test") { Phone = "old" },
        Size = new RecSize(1, 1),
        Location = new RecLocation { Country = "Old country", Region = "Old region" },
        Phones = [new RecPhone("old-1"), new RecPhone("old-2"), new RecPhone("old-3")]
    };

    private async Task SeedAsync(RecCustomer customer)
    {
        await using var context = CreateContext();
        context.Customers.Add(customer);
        await context.SaveChangesAsync();
    }

    private async Task<RecCustomer> ReloadAsync(int id)
    {
        await using var context = CreateContext();
        return await context.Customers.AsNoTracking().SingleAsync(customer => customer.Id == id);
    }

    private static async Task AssertMapped(RecCustomer reloaded)
    {
        await Assert.That(reloaded.Name).IsEqualTo("new");
        await Assert.That(reloaded.Address).IsEqualTo(new RecAddress { Street = "New street", City = "New city", Geo = new RecGeo { Lat = 50.45, Lng = 30.52 } });
        await Assert.That(reloaded.Billing).IsEqualTo(reloaded.Address);
        await Assert.That(reloaded.Billing).IsNotSameReferenceAs(reloaded.Address);
        await Assert.That(reloaded.Credit).IsEqualTo(new RecMoney(250m, "EUR"));
        await Assert.That(reloaded.Contact).IsEqualTo(new RecContact("new@mail.test") { Phone = "+380-1" });
        await Assert.That(reloaded.Size).IsEqualTo(new RecSize(50, 30));
        await Assert.That(reloaded.Location).IsEqualTo(new RecLocation { Country = "New city", Region = "New street" });
    }

    [Test]
    public async Task Tracked_owned_records_are_updated_or_replaced_and_persisted()
    {
        await SeedAsync(CreateExisting(1));

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 1);
            var address = customer.Address;
            var geo = customer.Address!.Geo;
            var billing = customer.Billing;
            var credit = customer.Credit;
            var contact = customer.Contact;
            var location = customer.Location;

            var result = RecCustomerUpdater.Map(CreateDto(), customer);

            await Assert.That(result).IsSameReferenceAs(customer);
            // Settable record members are updated in place.
            await Assert.That(customer.Address).IsSameReferenceAs(address);
            await Assert.That(customer.Address!.Geo).IsSameReferenceAs(geo);
            await Assert.That(customer.Billing).IsSameReferenceAs(billing);
            await Assert.That(customer.Location).IsSameReferenceAs(location);
            // Positional records cannot be updated in place, so they are replaced.
            await Assert.That(customer.Credit).IsNotSameReferenceAs(credit);
            await Assert.That(customer.Contact).IsNotSameReferenceAs(contact);

            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(1);
        await AssertMapped(reloaded);
        // Collections are skipped by default.
        await Assert.That(reloaded.Phones.Select(p => p.Number)).IsEquivalentTo(["old-1", "old-2", "old-3"]);
    }

    [Test]
    public async Task Missing_owned_records_are_created_and_persisted()
    {
        await SeedAsync(new RecCustomer { Id = 2, Name = "old" });

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 2);
            RecCustomerUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();
        }

        await AssertMapped(await ReloadAsync(2));
    }

    [Test]
    public async Task Detached_owner_with_owned_records_is_updated_and_persisted()
    {
        // No owned collection here: EF cannot re-attach OwnsMany items whose key is a shadow property.
        var existing = CreateExisting(3);
        existing.Phones = [];
        await SeedAsync(existing);

        var detached = await ReloadAsync(3);
        RecCustomerUpdater.Map(CreateDto(), detached);

        await using (var context = CreateContext())
        {
            context.Customers.Update(detached);
            await context.SaveChangesAsync();
        }

        await AssertMapped(await ReloadAsync(3));
    }

    [Test]
    public async Task Repeated_update_of_tracked_owned_records_is_persisted()
    {
        await SeedAsync(CreateExisting(4));

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 4);

            RecCustomerUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();

            var second = CreateDto();
            second.Credit = 999m;
            second.City = "Second city";
            RecCustomerUpdater.Map(second, customer);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(4);
        await Assert.That(reloaded.Credit).IsEqualTo(new RecMoney(999m, "EUR"));
        await Assert.That(reloaded.Address!.City).IsEqualTo("Second city");
        await Assert.That(reloaded.Billing!.City).IsEqualTo("Second city");
        await Assert.That(reloaded.Location.Country).IsEqualTo("Second city");
    }

    [Test]
    public async Task Owned_record_collections_are_replaced_and_persisted_with_update_policy()
    {
        await SeedAsync(CreateExisting(5));

        await using (var context = CreateContext())
        {
            var customer = await context.Customers.SingleAsync(c => c.Id == 5);
            RecCustomerCollectionUpdater.Map(CreateDto(), customer);
            await context.SaveChangesAsync();
        }

        var reloaded = await ReloadAsync(5);
        await Assert.That(reloaded.Phones.Select(p => p.Number)).IsEquivalentTo(["+380-1", "+380-2"]);
    }
}
