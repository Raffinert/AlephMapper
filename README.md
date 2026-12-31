[![Stand With Ukraine](https://raw.githubusercontent.com/vshymanskyy/StandWithUkraine/main/banner2-direct.svg)](https://stand-with-ukraine.pp.ua)

# AlephMapper

![AlephMapper icon](https://raw.githubusercontent.com/Raffinert/AlephMapper/main/assets/alephmapper-icon.png)

**Write a mapping once as ordinary C#. Use it in memory, as an EF Core projection, or to update an existing object.**

AlephMapper is a compile-time C# source generator. It turns your handwritten, expression-bodied mapping methods into reusable `Expression<Func<...>>` factories, update-in-place overloads, and explicitly requested mappings for compatible types. Nested mapping and helper calls can be inlined into generated expressions—without a runtime mapping configuration or a second implementation to maintain.

[![NuGet](https://img.shields.io/nuget/v/AlephMapper.svg)](https://www.nuget.org/packages/AlephMapper)
[![NuGet Downloads](https://img.shields.io/nuget/dt/AlephMapper.svg)](https://www.nuget.org/packages/AlephMapper)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/Raffinert/AlephMapper/blob/main/LICENSE)

Install it with `dotnet add package AlephMapper`, or see first what it replaces.

## Before and after

A common way to reuse a mapping in EF Core is to call it inside `Select` and add an `Include` for everything it touches:

```csharp
public static class OrderMapper
{
    public static OrderDto ToDto(Order order) => new()
    {
        Id = order.Id,
        Customer = FullName(order.Customer),
        Total = order.Lines.Sum(LineTotal)
    };

    private static string FullName(Customer customer) =>
        customer.FirstName + " " + customer.LastName;

    private static double LineTotal(OrderLine line) =>
        line.Price * line.Quantity;
}

var orders = await db.Orders
    .Include(o => o.Customer)
    .Include(o => o.Lines)
    .Select(o => OrderMapper.ToDto(o))
    .ToListAsync();
```

EF Core cannot see inside `ToDto`, so it loads whole entities and maps them on the client. Without lazy loading, forgetting `Include(o => o.Lines)` silently returns `Total = 0`.

**With AlephMapper**, make the class `partial`, add `[Projectable]`, and drop the `Include` calls:

```csharp
public static partial class OrderMapper
{
    [Projectable]
    public static OrderDto ToDto(Order order) => new()
    // ... same mapping and helpers as above
}

var orders = await db.Orders
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

The helpers are inlined into the generated expression, so the database reads only what the DTO needs. This is the SQL from EF Core 11 with SQLite:

```sql
SELECT "o"."Id", "c"."FirstName" || ' ' || "c"."LastName" AS "Customer", (
    SELECT COALESCE(SUM("o0"."Price" * CAST("o0"."Quantity" AS REAL)), 0.0)
    FROM "OrderLine" AS "o0"
    WHERE "o"."Id" = "o0"."OrderId") AS "Total"
FROM "Orders" AS "o"
INNER JOIN "Customer" AS "c" ON "o"."CustomerId" = "c"."Id"
```

| Approach | What remains |
| --- | --- |
| `Include` and a method call in `Select` | Unneeded columns, and wrong data when an `Include` is forgotten |
| Handwritten expression | Two copies of the mapping, one with every helper expanded |
| Expression compiled for in-memory use | One copy, but opaque stack traces and logic repeated between expressions |
| **AlephMapper** | One ordinary method; the expression is generated |

[Why AlephMapper](https://github.com/Raffinert/AlephMapper/blob/main/docs/why-alephmapper.md) walks through all four with code.

## Quick start

```shell
dotnet add package AlephMapper
```

Add `[Projectable]` to a `static` method with a body that [can be one expression](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md#mapping-bodies) in a `partial` type, such as a mapper class or [the DTO itself](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md#mappings-declared-on-a-dto):

```csharp
using AlephMapper;

public static partial class EmployeeMapper
{
    [Projectable]
    public static EmployeeDto ToDto(Employee employee) => new()
    {
        Id = employee.Id,
        Name = FullName(employee)
    };

    private static string FullName(Employee employee) =>
        employee.FirstName + " " + employee.LastName;
}
```

Use the original mapping in memory **or** the generated expression in EF Core:

```csharp
var dto = EmployeeMapper.ToDto(employee);

var employees = await db.Employees
    .Select(EmployeeMapper.ToDtoExpression())
    .ToListAsync();
```

AlephMapper inlines the `FullName` helper into the generated expression, so EF Core receives the mapping logic rather than a call to an arbitrary C# method. The database provider still determines which expression nodes it can translate.

## One mapping, several capabilities

| Attribute | What it generates |
| --- | --- |
| `[Projectable]` | An `<MethodName>Expression(...)` factory for LINQ and EF Core. The [name can be changed](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md#expression-names). |
| `[Updatable]` | An overload that updates an existing destination object. |
| `[Adapt]` | Explicit map, projection, and optionally update methods for another compatible source/destination pair. |

### Update an existing object

```csharp
public static partial class PersonMapper
{
    [Updatable]
    public static Person Map(PersonUpdateDto source) => new()
    {
        FirstName = source.FirstName,
        LastName = source.LastName
    };
}

var person = await db.People.FindAsync(id);
PersonMapper.Map(request, dest: person!); // Generated overload.
await db.SaveChangesAsync();
```

This reuses the handwritten assignments without replacing the tracked entity. Collection updates are opt-in; see [advanced usage](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md).

### Adapt a mapping to compatible types

```csharp
public static partial class PersonMapper
{
    [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "ToEmployeeDto")]
    public static PersonDto ToPersonDto(Person person) => new()
    {
        Id = person.Id,
        Name = person.Name
    };
}

var employeeDto = PersonMapper.ToEmployeeDto(employee);
var query = db.Employees.Select(PersonMapper.ToEmployeeDto()); // Expression overload.
```

`[Adapt]` generates only the explicitly requested compatible pairs; it does not discover mappings by convention. See the [adaptation guide](https://github.com/Raffinert/AlephMapper/blob/main/docs/Adapt-Attribute.md).

## Compose mappings and predicates

Supported helpers, nested mappings and calculated properties are inlined at compile time:

```csharp
public static partial class OrderMapper
{
    [Projectable]
    public static OrderDto ToDto(Order order) => new()
    {
        Id = order.Id,
        Lines = order.Lines.Select(ToLineDto).ToList()
    };

    private static OrderLineDto ToLineDto(OrderLine line) => new()
    {
        ProductId = line.ProductId,
        Quantity = line.Quantity
    };
}

var orders = await db.Orders
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

A `[Projectable]` method returning `bool` also generates an `Expression<Func<T, bool>>` factory for `Where`.

### Build queries at runtime

AlephMapper expands composition that is known at compile time. When the shape of a query depends on user input, such as optional filters or a list of search terms, combine the generated expressions with our companion library [Raffinert.Expressions](https://github.com/Raffinert/Expressions):

```csharp
using Raffinert.Expressions;

// IsOpen and ToDto are ordinary [Projectable] methods.
var filter = Expr<Order>.Create(OrderMapper.IsOpenExpression())
    .AndIf(minAmount is not null, order => order.Amount >= minAmount);

var orders = await db.Orders
    .Where(filter)
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

The amount condition is in the SQL only when `minAmount` has a value. The library also has a `PredicateBuilder<T>` for `Or` chains, and can add, replace or remove members of a projection.

## Modern C# support

AlephMapper supports compatible C# `switch` expressions, collection expressions, and C# 14 instance extension methods and getter-only expression properties.

Collection expressions such as `[]`, `[a, b]` and `[.. order.Lines.Select(ToLineDto)]` are not allowed in expression trees, so generated expressions rewrite them into array or list creations and `Enumerable.Concat`/`ToList`/`ToArray` calls, based on the target type (arrays, `List<T>`, `IEnumerable<T>`/`IReadOnlyList<T>`/`IList<T>`-style interfaces, and concrete collections with an `IEnumerable<T>` constructor or collection initializer).

Named arguments, such as `new OrderDto(Id: order.Id, Name: order.Name)`, are rewritten into positional arguments in generated expressions for the same reason.

For example:

```csharp
public static partial class OrderExtensions
{
    extension(Order order)
    {
        [Projectable]
        public decimal AmountWithTax => order.Amount * 1.25m;
    }
}

var amounts = db.Orders
    .Select(OrderExtensions.AmountWithTaxExpression());
```

C# 14 extension methods support projections, updates, and adaptations. Extension properties support projections only.

`switch` lowering can re-evaluate an input or inlined arguments; use side-effect-free expressions. Not every pattern or generated expression is supported by every provider. Check the [extension-member compatibility matrix](https://github.com/Raffinert/AlephMapper/blob/main/docs/extension-members-compatibility-matrix.md) and [switch-pattern support matrix](https://github.com/Raffinert/AlephMapper/blob/main/docs/switch-parity-matrix.md).

## Null handling

Expression trees do not allow `?.`, so AlephMapper has to replace it. By default (`NullConditionalRewrite.Auto`), the return type decides how:

```csharp
[Projectable]
public static partial class PersonMapper
{
    // For Select: becomes a null check, so a missing address produces null.
    // person.Address != null ? person.Address.City : null
    public static PersonDto ToDto(Person person) => new()
    {
        City = person.Address?.City
    };

    // For Where: returns bool, so ?. is removed from member paths and the SQL stays simple.
    // person.Address.City == "Kyiv"
    public static bool IsInKyiv(Person person) => person.Address?.City == "Kyiv";
}
```

For a member path, a database returns NULL when an object is missing, so the predicate matches the same rows. Other values, such as `person.Address?.Residents.Any()`, keep the null check. In memory, a compiled predicate expression throws `NullReferenceException` for a missing `Address`, so call the original method there.

The null check repeats the receiver. LINQ queries such as `order.Lines.FirstOrDefault()?.Name` are supported, but in a projection a receiver that calls your own method, such as `GetAddress()?.City`, reports `AM0016` and no expression is generated. Set `NullConditionalRewrite.Rewrite` or `Ignore` to choose the behavior yourself. Before 0.10.0, `Ignore` was the default for everything. See [advanced usage](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md#null-conditional-expressions) for the policies and their limits.

## How it compares

These libraries overlap, but start from different places. The main question is what you want to write by hand.

| Library | You write | EF Core projection | Update an existing object |
| --- | --- | --- | --- |
| **AlephMapper** | The mapping, as an ordinary C# method | Generated from that method; pass it to `Select` | `[Updatable]` generates an overload from the same method |
| [Mapperly](https://github.com/riok/mapperly) | A partial method declaration, plus configuration where members differ | Generated `IQueryable<T>` or `Expression<Func<...>>` mapping; can inline expression-bodied custom methods | Yes, through a separately declared method |
| [Facet](https://github.com/Tim-Maes/Facet) | An attribute that selects members; the DTO itself is generated | Generated `Projection` expression | Yes, through extension packages |
| [Projectables](https://github.com/EFNext/EntityFrameworkCore.Projectables) | Computed properties, methods, and constructors | Calls inside a query are expanded at runtime after `UseProjectables()` | Not a documented feature |
| [ExpressiveSharp](https://github.com/EFNext/ExpressiveSharp) | Computed members and queries in modern C# | Members are expanded at runtime, with EF Core integration available | Not a documented feature |

**Choose AlephMapper** when you want to keep explicit mapping code and reuse it for projections and updates.

**Choose something else** when:

- **You want members matched by name.** Mapperly does this and reports members it could not map. AlephMapper maps only what you assign and does not warn about a forgotten DTO property.
- **You do not want to write DTOs.** Facet generates them from your domain model.
- **You want to call computed members directly inside any query.** Projectables and its successor ExpressiveSharp do this. With AlephMapper, you pass a generated expression to the query explicitly.
- **You need to build expressions at runtime.** [Raffinert.Expressions](https://github.com/Raffinert/Expressions) does this, and [works together with AlephMapper](https://github.com/Raffinert/AlephMapper#build-queries-at-runtime).

Compared with each project's public documentation in December 2026. Corrections are welcome as [issues](https://github.com/Raffinert/AlephMapper/issues).

## Why "Aleph"?

In Jorge Luis Borges's story *The Aleph*, the Aleph is a single point that contains all other points. Here, that point is your mapping method: the in-memory mapping, the EF Core projection, and the update of an existing object all come from it. The logo represents that idea with ribbons converging on a single luminous point.

## AI agent skill

Use the portable skill to help coding agents apply the correct generated APIs and expansion rules:

```shell
npx skills add Raffinert/AlephMapper --skill alephmapper
```

The skill is stored in [`.agents/skills/alephmapper/`](https://github.com/Raffinert/AlephMapper/tree/main/.agents/skills/alephmapper/).

## Documentation

- [Why AlephMapper: one mapping, four approaches](https://github.com/Raffinert/AlephMapper/blob/main/docs/why-alephmapper.md)
- [Installation, compiler compatibility, and package references](https://github.com/Raffinert/AlephMapper/blob/main/docs/installation-and-compatibility.md)
- [Generated API reference and runnable examples](https://github.com/Raffinert/AlephMapper/blob/main/docs/generated-api-reference.md)
- [Diagnostic catalog](https://github.com/Raffinert/AlephMapper/blob/main/docs/diagnostics.md)
- [Advanced usage, null handling, and troubleshooting](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md)
- [`[Adapt]` reference](https://github.com/Raffinert/AlephMapper/blob/main/docs/Adapt-Attribute.md)
- [C# 14 extension-member compatibility](https://github.com/Raffinert/AlephMapper/blob/main/docs/extension-members-compatibility-matrix.md)
- [Switch-pattern support and evaluation semantics](https://github.com/Raffinert/AlephMapper/blob/main/docs/switch-parity-matrix.md)
- [Sample application](https://github.com/Raffinert/AlephMapper/tree/main/examples/SampleApp)
- [Contributing and architecture](https://github.com/Raffinert/AlephMapper/blob/main/CONTRIBUTING.md)
- [Releasing and support](https://github.com/Raffinert/AlephMapper/blob/main/docs/releasing-and-support.md)

AlephMapper is [MIT licensed](https://github.com/Raffinert/AlephMapper/blob/main/LICENSE). Thanks to the [contributors](https://github.com/Raffinert/AlephMapper/graphs/contributors). See also our [statement on Russia's war against Ukraine](https://github.com/Raffinert/AlephMapper/blob/main/docs/terms-of-use.md). [Feedback and issues](https://github.com/Raffinert/AlephMapper/issues) are welcome.
